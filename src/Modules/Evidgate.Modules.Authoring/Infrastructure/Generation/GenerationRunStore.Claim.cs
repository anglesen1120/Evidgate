using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

internal sealed partial class GenerationRunStore
{
    /// <summary>
    /// Locks the generation row for its running window: reconciles a finished row whose call cost was still unknown,
    /// returns for any other terminal row, defers on a live lease, fails a stale running row from the ledger, and starts
    /// a queued row (kill switch and inputs checked before any call is made).
    /// </summary>
    /// <param name="orgId">The organization from the task envelope.</param>
    /// <param name="generationId">The generation row to run.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<RunClaim> ClaimAsync(Guid orgId, Guid generationId, CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(orgId, null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        using var unit = audit.BeginUnit();
        var row = await LockRowAsync(orgId, generationId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return new RunClaim(RunClaimKind.Nothing, null);
        }

        var now = time.GetUtcNow();
        if (IsTerminal(row.State))
        {
            return await HandleFinishedAsync(scope, orgId, row, now, cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(row.State, "running", StringComparison.Ordinal))
        {
            return await HandleRunningAsync(scope, orgId, row, now, cancellationToken).ConfigureAwait(false);
        }

        if (!string.Equals(row.State, "queued", StringComparison.Ordinal))
        {
            return new RunClaim(RunClaimKind.Nothing, null);
        }

        return await StartQueuedAsync(scope, orgId, row, now, cancellationToken).ConfigureAwait(false);
    }

    private async Task<RunClaim> HandleFinishedAsync(
        ITenantScope scope,
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var started = row.StartedAt;
        if (row.CostMicro is not null
            || started is null
            || row.State is not ("failed" or "canceled"))
        {
            return new RunClaim(RunClaimKind.Nothing, null);
        }

        if (now - started.Value < LeaseWindow)
        {
            return new RunClaim(RunClaimKind.Deferred, null);
        }

        var call = await gateway.FindCallAsync(orgId, row.Id, cancellationToken).ConfigureAwait(false);
        if (call.Pending)
        {
            return new RunClaim(RunClaimKind.Deferred, null);
        }

        await RecordLateAsync(scope, orgId, row, call, cancellationToken).ConfigureAwait(false);
        return new RunClaim(RunClaimKind.Nothing, null);
    }

    private async Task<RunClaim> HandleRunningAsync(
        ITenantScope scope,
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (row.StartedAt is { } started && now - started < LeaseWindow)
        {
            return new RunClaim(RunClaimKind.Deferred, null);
        }

        var call = await gateway.FindCallAsync(orgId, row.Id, cancellationToken).ConfigureAwait(false);
        var terminal = GenerationRunMapping.WithCall(GenerationRunMapping.Interrupted(), call, row.Id);
        await FinishWithAuditAsync(scope, orgId, row, terminal, "[]", 0, cancellationToken).ConfigureAwait(false);
        return call.Pending
            ? new RunClaim(RunClaimKind.Deferred, null)
            : new RunClaim(RunClaimKind.Nothing, null);
    }

    private async Task<RunClaim> StartQueuedAsync(
        ITenantScope scope,
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await db.ExecuteAsync(
            AuthoringGenerationSql.MarkRunning,
            new { org_id = orgId, id = row.Id, now },
            cancellationToken).ConfigureAwait(false);

        if (await gateway.CheckAccessAsync(row.ProjectId, cancellationToken).ConfigureAwait(false)
            is AuthoringLlmRefusal.ProviderDisabled or AuthoringLlmRefusal.KillSwitch)
        {
            var blocked = new GenerationTerminal(
                "blocked", "blocked_kill_switch", GenerationRunMapping.GenerateStage,
                GenerationErrors.HealingUnavailableCode, false, 0, null);
            await FinishWithAuditAsync(scope, orgId, row, blocked, "[]", 0, cancellationToken).ConfigureAwait(false);
            return new RunClaim(RunClaimKind.Nothing, null);
        }

        var (work, failure) = await ReadInputsAsync(orgId, row, cancellationToken).ConfigureAwait(false);
        if (work is null)
        {
            var token = failure ?? "input_unavailable";
            var terminal = new GenerationTerminal(
                "failed", "error", GenerationRunMapping.GenerateStage, token, false, 0, null);
            await FinishWithAuditAsync(scope, orgId, row, terminal, "[]", 0, cancellationToken).ConfigureAwait(false);
            return new RunClaim(RunClaimKind.Nothing, null);
        }

        // Here the row leaves queued, once, so a task retry or a replayed request never records a second time.
        var lost = await InjectionAttemptEvents.RecordAsync(
            db,
            orgId,
            row.ProjectId,
            row.Id,
            InjectionDetector.Scan(work.Envelope.Inputs, gateway.Redact),
            cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        EvidgateTelemetry.RecordInjectionEventsLost(lost);
        return new RunClaim(RunClaimKind.Work, work);
    }

    private async Task<(RunWork? Work, string? Failure)> ReadInputsAsync(
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        CancellationToken cancellationToken)
    {
        var refs = ParseInputRefs(row.InputRefs);
        var spec = RunSpec(row, refs);
        var settingsPin = SettingsPin.Parse(row.AiSettingsRef);
        var profilePin = RoleProfilePin.Parse(row.RoleProfileRef);
        if (spec is null || settingsPin is null || (profilePin is null && RoleProfilePin.UnprofiledHashOf(row.RoleProfileRef) is null))
        {
            return (null, "input_unavailable");
        }

        if (await ReadPinnedInputsAsync(orgId, row, spec, settingsPin, profilePin, cancellationToken)
                .ConfigureAwait(false) is not { } pinned)
        {
            return (null, "input_unavailable");
        }

        var (settings, profile, source) = pinned;
        var settingsText = GenerationEnvelopeBuilder.PromptText(settings.ToJson());
        var profileText = profile is null ? null : GenerationEnvelopeBuilder.PromptText(profile.ToJson());
        var note = profile is null
            ? null
            : (await uses.RunNoteAsync(orgId, row.Id, cancellationToken).ConfigureAwait(false))?.Note;
        var envelope = GenerationEnvelopeBuilder.Build(source, settingsText, profileText, note);
        if (!GenerationEnvelopeBuilder.Fits(envelope))
        {
            return (null, "input_too_large");
        }

        // A rebuild asks for a new attempt, so a stored answer never serves it.
        var cached = string.Equals(spec.Action, GenerationActionSpec.RebuildAction, StringComparison.Ordinal)
            ? null
            : await cache.FindAsync(
                orgId,
                row.ProjectId,
                row.CacheKey,
                row.OutputSchemaVersion,
                content => GenerationOutput.Parse(
                    spec,
                    schemas.Value,
                    content,
                    source.ChecklistItemIds,
                    source.Targets,
                    settings.PriorityCriteria,
                    source.Records) is not null,
                cancellationToken).ConfigureAwait(false);

        return (new RunWork(row, spec, source, envelope, cached, settings.PriorityCriteria), null);
    }

    private async Task<(AiSettingsDocument Settings, RoleProfileDocument? Profile, GenerationSource Source)?> ReadPinnedInputsAsync(
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        GenerationActionSpec spec,
        SettingsPin settingsPin,
        RoleProfilePin? profilePin,
        CancellationToken cancellationToken)
    {
        var settings = await inputs.PinnedSettingsAsync(orgId, row.ProjectId, settingsPin, cancellationToken).ConfigureAwait(false);
        if (settings is null)
        {
            return null;
        }

        var profile = profilePin is null
            ? null
            : await inputs.PinnedProfileAsync(orgId, row.ProjectId, profilePin, row.OutputKind, cancellationToken)
                .ConfigureAwait(false);
        if (profilePin is not null && profile is null)
        {
            return null;
        }

        var source = await ReadSourceAsync(orgId, row, spec, cancellationToken).ConfigureAwait(false);
        return source is null ? null : (settings, profile, source);
    }

    // The same reads the request made: a source that changed, was deleted or can no longer take drafts is refused here,
    // before a call is paid for.
    private async Task<GenerationSource?> ReadSourceAsync(
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        GenerationActionSpec spec,
        CancellationToken cancellationToken)
    {
        var refs = ParseInputRefs(row.InputRefs);
        GenerationSource? source = null;
        if (spec.IsResultText)
        {
            source = await results.PinnedAsync(orgId, row.ProjectId, refs, cancellationToken).ConfigureAwait(false);
        }
        else if (spec.IsTargeted)
        {
            if (refs.Targets(spec.Action) is { } targets)
            {
                (source, _) = await sources.TargetsAsync(orgId, row.ProjectId, targets, null, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        else if (string.Equals(spec.Action, GenerationActionSpec.TestCaseAction, StringComparison.Ordinal))
        {
            if (refs.BugId is { } bugId && refs.ItemIds.Count == 1)
            {
                (source, _) = await sources.BugAsync(orgId, row.ProjectId, bugId, refs.ItemIds[0], null, cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (refs.ItemIds.Count > 0)
            {
                (source, _) = await sources.TestCasesAsync(orgId, row.ProjectId, refs.ItemIds, null, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        else if (refs.RequirementVersionIds.Count > 0)
        {
            (source, _) = await sources.ChecklistFromPinsAsync(
                orgId, row.ProjectId, FirstGuid(row.IntakeIds), refs.RequirementVersionIds, refs.NodeId, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (FirstGuid(row.IntakeIds) is { } intakeId && refs.NodeId is { } nodeId)
        {
            (source, _) = await sources.ChecklistAsync(orgId, row.ProjectId, intakeId, nodeId, cancellationToken)
                .ConfigureAwait(false);
        }

        return string.Equals(source?.InputHash, row.InputHash, StringComparison.Ordinal) ? source : null;
    }

    private static Guid? FirstGuid(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() == 0)
            {
                return null;
            }

            return ReadGuid(document.RootElement[0]);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal sealed record InputRefs(
        Guid? NodeId,
        IReadOnlyList<Guid> ItemIds,
        AuthoringEntityKind? TargetKind,
        IReadOnlyList<Guid> TargetIds,
        bool ConfirmEdited,
        string? TargetLanguage,
        IReadOnlyList<Guid> RequirementVersionIds,
        Guid? BugId)
    {
        public Guid? ReleaseId { get; init; }

        public Guid? DecisionId { get; init; }

        public Guid? RunId { get; init; }

        public int? EvidenceRevision { get; init; }

        public GenerationTargetRequest? Targets(string action) => TargetKind is { } kind && TargetIds.Count > 0
            ? new GenerationTargetRequest(action, kind, TargetIds, ConfirmEdited, TargetLanguage)
            : null;
    }

    // The spec variant a queued row runs: the requirements or bug prompt its stored references pin.
    private static GenerationActionSpec? RunSpec(AuthoringGenerationSql.RunRow row) => RunSpec(row, ParseInputRefs(row.InputRefs));

    private static GenerationActionSpec? RunSpec(AuthoringGenerationSql.RunRow row, InputRefs refs) =>
        GenerationActionSpec.For(row.Action, row.OutputKind)?
            .Variant(refs.RequirementVersionIds.Count, refs.BugId is not null);

    internal static InputRefs ParseInputRefs(string json)
    {
        var none = new InputRefs(null, [], null, [], false, null, [], null);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return none;
            }

            var kind = root.TryGetProperty("target_kind", out var kindElement) ? kindElement.GetString() : null;
            return new InputRefs(
                root.TryGetProperty("feature_node_id", out var nodeElement) ? ReadGuid(nodeElement) : null,
                Guids(root, "checklist_item_ids"),
                Enum.GetValues<AuthoringEntityKind>()
                    .Where(value => AuthoringWireValues.EntityKindName(value) == kind)
                    .Select(value => (AuthoringEntityKind?)value)
                    .FirstOrDefault(),
                Guids(root, "target_ids"),
                root.TryGetProperty("confirm_edited", out var confirm) && confirm.ValueKind == JsonValueKind.True,
                root.TryGetProperty("target_language", out var language) ? language.GetString() : null,
                Guids(root, "requirement_version_ids"),
                root.TryGetProperty("bug_id", out var bugElement) ? ReadGuid(bugElement) : null)
            {
                ReleaseId = root.TryGetProperty("release_id", out var release) ? ReadGuid(release) : null,
                DecisionId = root.TryGetProperty("decision_id", out var decision) ? ReadGuid(decision) : null,
                RunId = root.TryGetProperty("run_id", out var run) ? ReadGuid(run) : null,
                EvidenceRevision = root.TryGetProperty("evidence_revision", out var revision)
                    && revision.ValueKind == JsonValueKind.Number && revision.TryGetInt32(out var number)
                        ? number
                        : null,
            };
        }
        catch (JsonException)
        {
            return none;
        }
    }

    private static Guid[] Guids(JsonElement root, string name) =>
        root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(ReadGuid).OfType<Guid>().ToArray()
            : [];

    private static Guid? ReadGuid(JsonElement element) =>
        element.ValueKind == JsonValueKind.String && Guid.TryParseExact(element.GetString(), "D", out var id) ? id : null;
}
