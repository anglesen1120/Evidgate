using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Application.Intake;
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

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new RunClaim(RunClaimKind.Work, work);
    }

    private async Task<(RunWork? Work, string? Failure)> ReadInputsAsync(
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        CancellationToken cancellationToken)
    {
        var intakeId = FirstGuid(row.IntakeIds);
        var refs = ParseInputRefs(row.InputRefs);
        var settingsPin = SettingsPin.Parse(row.AiSettingsRef);
        var profilePin = RoleProfilePin.Parse(row.RoleProfileRef);
        if (intakeId is null || refs.NodeId is null || refs.TextHash is null || settingsPin is null || profilePin is null)
        {
            return (null, "input_unavailable");
        }

        var settings = await inputs.PinnedSettingsAsync(orgId, row.ProjectId, settingsPin, cancellationToken).ConfigureAwait(false);
        var profile = await inputs.PinnedProfileAsync(orgId, row.ProjectId, profilePin, row.OutputKind, cancellationToken).ConfigureAwait(false);
        if (settings is null || profile is null)
        {
            return (null, "input_unavailable");
        }

        var intake = await db.QuerySingleOrDefaultAsync<AuthoringGenerationSql.RunIntakeRow>(
            AuthoringGenerationSql.IntakeForRun,
            new { org_id = orgId, project_id = row.ProjectId, id = intakeId.Value },
            cancellationToken).ConfigureAwait(false);
        if (intake is null
            || string.Equals(intake.Kind, "image", StringComparison.Ordinal)
            || !string.Equals(intake.State, "ready", StringComparison.Ordinal)
            || string.IsNullOrEmpty(intake.Text)
            || !string.Equals(intake.TextHash, refs.TextHash, StringComparison.Ordinal)
            || (intake.TextHash is not null && !string.Equals(IntakeText.Hash(intake.Text), intake.TextHash, StringComparison.Ordinal)))
        {
            return (null, "input_unavailable");
        }

        var node = await db.QuerySingleOrDefaultAsync<AuthoringGenerationSql.LiveNodeRow>(
            AuthoringGenerationSql.LiveNode,
            new { org_id = orgId, project_id = row.ProjectId, id = refs.NodeId.Value },
            cancellationToken).ConfigureAwait(false);
        // The node may have changed kind since the request: the writer would refuse the drafts only after the call is paid.
        if (node is null || !FeatureNodeKinds.ItemParentKinds.Contains(node.Kind, StringComparer.Ordinal))
        {
            return (null, "input_unavailable");
        }

        var nodeTitle = node.Title;

        var settingsText = GenerationEnvelopeBuilder.PromptText(settings.ToJson());
        var profileText = GenerationEnvelopeBuilder.PromptText(profile.ToJson());
        var envelope = GenerationEnvelopeBuilder.Build(intakeId.Value, intake.Text, settingsText, profileText, nodeTitle);
        if (!GenerationEnvelopeBuilder.Fits(envelope))
        {
            return (null, "input_too_large");
        }

        return (new RunWork(row, intakeId.Value, refs.NodeId.Value, intake.Text, nodeTitle, settingsText, profileText), null);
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

            var first = document.RootElement[0];
            return first.ValueKind == JsonValueKind.String
                && Guid.TryParseExact(first.GetString(), "D", out var id)
                ? id
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static (Guid? NodeId, string? TextHash) ParseInputRefs(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }

            Guid? nodeId = null;
            if (root.TryGetProperty("feature_node_id", out var nodeElement)
                && nodeElement.ValueKind == JsonValueKind.String
                && Guid.TryParseExact(nodeElement.GetString(), "D", out var parsedNode))
            {
                nodeId = parsedNode;
            }

            var textHash = root.TryGetProperty("text_hash", out var hashElement)
                && hashElement.ValueKind == JsonValueKind.String
                ? hashElement.GetString()
                : null;
            return (nodeId, textHash);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }
}
