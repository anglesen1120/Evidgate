using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Healing.Contracts;
using Mediator;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>
/// Asks for one generation: a checklist from a ready intake, test cases for checklist items, or a rebuild or
/// translation of drafts. The request is
/// validated, replayed by its idempotency key, checked read-only in the preflight order, then the row is queued and its
/// run task enqueued in one transaction.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Action">The requested generation action.</param>
/// <param name="IntakeId">The ready intake the checklist is generated from.</param>
/// <param name="FeatureNodeId">An optional target node that must equal the intake's own.</param>
/// <param name="RoleProfileId">The custom role profile or seed template id.</param>
/// <param name="RoleProfileVersionNo">The requested profile version, or null for the current one.</param>
/// <param name="RunNote">A note for this run only.</param>
/// <param name="IdempotencyKey">The client's idempotency key.</param>
/// <param name="RoleProfileSource">The source the caller named for the profile (<c>custom</c> or <c>seed</c>); it must match what the id resolves to.</param>
/// <param name="RequestError">A shape error the route found in the body, answered after the project checks and before the preflight.</param>
/// <param name="ChecklistItemIds">The items test cases are asked for, or the item targets of a rebuild or translate.</param>
/// <param name="ManualCaseIds">The case targets of a rebuild or translate.</param>
/// <param name="TargetLanguage">The language a translate writes in.</param>
/// <param name="ConfirmEdited">A rebuild may replace a draft a person edited.</param>
/// <param name="RequirementIds">The requirements a checklist is generated from, beside or instead of the intake.</param>
/// <param name="BugId">The tracker bug a test-case run writes regression cases for.</param>
/// <param name="ReleaseId">The release a release summary is written for.</param>
/// <param name="RunId">The run a failure triage reads.</param>
/// <param name="EvidenceRevision">The frozen revision of that run, or null for the newest.</param>
internal sealed record StartGenerationCommand(
    Guid ProjectId,
    string? Action,
    Guid? IntakeId,
    Guid? FeatureNodeId,
    Guid? RoleProfileId,
    int? RoleProfileVersionNo,
    string? RunNote,
    string? IdempotencyKey,
    string? RoleProfileSource = null,
    Error? RequestError = null,
    IReadOnlyList<Guid>? ChecklistItemIds = null,
    IReadOnlyList<Guid>? ManualCaseIds = null,
    string? TargetLanguage = null,
    bool? ConfirmEdited = null,
    IReadOnlyList<Guid>? RequirementIds = null,
    Guid? BugId = null,
    Guid? ReleaseId = null,
    Guid? RunId = null,
    int? EvidenceRevision = null) : ICommand<Result<GenerationCreateResponse>>
{
    /// <summary>The note is tenant text: it never appears in a diagnostic.</summary>
    public override string ToString() => $"StartGenerationCommand {{ ProjectId = {ProjectId}, Action = {Action} }}";

    /// <summary>The members the create route shares with the estimate route.</summary>
    internal GenerationAsk Ask => new(
        ProjectId, Action, IntakeId, FeatureNodeId, RoleProfileId, RoleProfileVersionNo, RunNote, RoleProfileSource,
        ChecklistItemIds, ManualCaseIds, TargetLanguage, ConfirmEdited, RequirementIds, BugId, ReleaseId, RunId,
        EvidenceRevision);
}

/// <summary>The queued generation the start answers with.</summary>
/// <param name="GenerationId">The generation id.</param>
/// <param name="State">The row's current state.</param>
/// <param name="ModelTier">The routed model tier.</param>
/// <param name="CacheHit">Whether a stored answer serves the run instead of a call.</param>
/// <param name="CreditCostMicro">What one call holds before it is sent, as the gateway reports it; 0 on a cache hit.</param>
internal sealed record GenerationCreateResponse(
    Guid GenerationId,
    string State,
    string ModelTier,
    bool CacheHit,
    long CreditCostMicro);

/// <summary>Handler of <see cref="StartGenerationCommand"/>: read-only preflight, then one queued row and its task.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, for the requesting membership.</param>
/// <param name="tenant">The request's tenant context, for the project scope check.</param>
/// <param name="planner">The read steps shared with the estimate.</param>
/// <param name="uses">Writes which settings version and role profile the run uses.</param>
/// <param name="gateway">The LLM gateway seam, for the access and credit preflight.</param>
/// <param name="outbox">The outbox the run task is written to.</param>
/// <param name="audit">The audit trail; the start suppresses its entry because the run records the batch once.</param>
[AuditedAction("authoring.generation.create")]
[Permission(Permissions.Authoring.Generate)]
internal sealed class StartGenerationCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    GenerationPlanner planner,
    GenerationUseRecorder uses,
    IAuthoringLlmGateway gateway,
    IOutboxWriter outbox,
    IAuditTrail audit) : ICommandHandler<StartGenerationCommand, Result<GenerationCreateResponse>>
{
    private sealed record Plan(PreparedGeneration Prepared, GenerationQuote Quote);

    /// <inheritdoc />
    public async ValueTask<Result<GenerationCreateResponse>> Handle(
        StartGenerationCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(StartGenerationCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<GenerationCreateResponse>(scopeError);
        }

        var orgId = scopes.Require().OrgId;
        if (await AuthoringProjectProbe.MissingAsync(db, orgId, command.ProjectId, cancellationToken).ConfigureAwait(false) is { } missing)
        {
            return Result.Failure<GenerationCreateResponse>(missing);
        }

        if (command.RequestError is { } shape)
        {
            return Result.Failure<GenerationCreateResponse>(shape);
        }

        if (Validate(command) is { } validation)
        {
            return Result.Failure<GenerationCreateResponse>(validation);
        }

        var requestHash = RequestHash(command);
        var actor = await ManualCaseActor.MembershipIdAsync(db, principals, orgId, cancellationToken).ConfigureAwait(false);

        if (await ReplayAsync(orgId, command, requestHash, cancellationToken).ConfigureAwait(false) is { } replay)
        {
            audit.Suppress();
            return replay;
        }

        var (plan, error) = await PlanAsync(orgId, command, cancellationToken).ConfigureAwait(false);
        if (plan is null)
        {
            return Result.Failure<GenerationCreateResponse>(error!);
        }

        var response = await WriteAsync(orgId, command, plan, requestHash, actor, cancellationToken).ConfigureAwait(false);
        audit.Suppress();
        return response;
    }

    private static Error? Validate(StartGenerationCommand command)
    {
        if (GenerationPlanner.Validate(command.Ask) is { } error)
        {
            return error;
        }

        if (string.IsNullOrWhiteSpace(command.IdempotencyKey))
        {
            return GenerationErrors.Invalid("/idempotency_key", "required", "an idempotency key is required");
        }

        return command.IdempotencyKey.Length > 200
            ? GenerationErrors.Invalid("/idempotency_key", "too_long", "the idempotency key is too long")
            : null;
    }

    internal static string RequestHash(StartGenerationCommand command)
    {
        var canonical = new JsonObject
        {
            ["action"] = command.Action,
            ["intake_id"] = command.IntakeId?.ToString("D", CultureInfo.InvariantCulture),
            ["feature_node_id"] = command.FeatureNodeId?.ToString("D", CultureInfo.InvariantCulture),
            ["role_profile_ref"] = new JsonObject
            {
                ["profile_id"] = command.RoleProfileId?.ToString("D", CultureInfo.InvariantCulture),
                ["version_no"] = command.RoleProfileVersionNo,
                ["source"] = command.RoleProfileSource,
            },
            ["run_note"] = command.RunNote,
        };

        // Added only when sent, so the digest of a stored checklist request stays what it was.
        if (command.ChecklistItemIds is { } itemIds)
        {
            canonical["checklist_item_ids"] = Ids(itemIds);
        }

        if (command.ManualCaseIds is { } caseIds)
        {
            canonical["manual_case_ids"] = Ids(caseIds);
        }

        if (command.TargetLanguage is { } language)
        {
            canonical["target_language"] = language;
        }

        if (command.ConfirmEdited is { } confirm)
        {
            canonical["confirm_edited"] = confirm;
        }

        if (command.RequirementIds is { } requirementIds)
        {
            canonical["requirement_ids"] = Ids(requirementIds);
        }

        if (command.BugId is { } bugId)
        {
            canonical["bug_id"] = bugId.ToString("D", CultureInfo.InvariantCulture);
        }

        AddResultMembers(canonical, command);
        return CanonicalHash.Compute(canonical.ToJsonString());
    }

    private static void AddResultMembers(JsonObject canonical, StartGenerationCommand command)
    {
        if (command.ReleaseId is { } releaseId)
        {
            canonical["release_id"] = releaseId.ToString("D", CultureInfo.InvariantCulture);
        }

        if (command.RunId is { } runId)
        {
            canonical["run_id"] = runId.ToString("D", CultureInfo.InvariantCulture);
        }

        if (command.EvidenceRevision is { } revision)
        {
            canonical["evidence_revision"] = revision;
        }
    }

    private static JsonArray Ids(IReadOnlyList<Guid> ids) =>
        new([.. ids.Order().Select(id => (JsonNode?)id.ToString("D", CultureInfo.InvariantCulture))]);

    private async Task<Result<GenerationCreateResponse>?> ReplayAsync(
        Guid orgId,
        StartGenerationCommand command,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var existing = await db.QuerySingleOrDefaultAsync<AuthoringGenerationSql.ReplayRow>(
            AuthoringGenerationSql.ByKey,
            new { org_id = orgId, project_id = command.ProjectId, idempotency_key = command.IdempotencyKey! },
            cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return null;
        }

        if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
        {
            return Result.Failure<GenerationCreateResponse>(
                Error.Conflict(ApiErrorCode.IdempotencyConflict, "this idempotency key was used for a different request"));
        }

        return Result.Success(Receipt(command, existing), StatusCodes.Status202Accepted);
    }

    // A replay reads no project data, so it quotes the action's ceiling over its instructions alone.
    private GenerationCreateResponse Receipt(StartGenerationCommand command, AuthoringGenerationSql.ReplayRow row)
    {
        var spec = GenerationActionSpec.For(command.Ask.Action, command.Ask.OutputKind)!;
        return new(
            row.Id, row.State, row.ModelTier, row.CacheHit, Cost(row.CacheHit, row.Model, spec.Instructions.Length, spec));
    }

    private long Cost(bool cacheHit, string model, long inputChars, GenerationActionSpec spec) =>
        cacheHit ? 0 : gateway.CallReserveMicro(model, inputChars, planner.MaxOutputTokens(spec));

    // The preflight order: inputs, access, profile, credit, routing. A stored answer needs no credit.
    private async Task<(Plan? Plan, Error? Error)> PlanAsync(
        Guid orgId,
        StartGenerationCommand command,
        CancellationToken cancellationToken)
    {
        var (prepared, error) = await planner.PrepareAsync(orgId, command.Ask, cancellationToken).ConfigureAwait(false);
        if (prepared is null)
        {
            return (null, error);
        }

        if (await gateway.CheckAccessAsync(command.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return (null, AccessError(refusal));
        }

        if (prepared.Refusal is { } unusable)
        {
            return (null, unusable);
        }

        var quote = await planner.QuoteAsync(orgId, command.ProjectId, prepared, cancellationToken).ConfigureAwait(false);
        if (quote is not { CacheHit: true }
            && !await gateway
                .HasCreditAsync(
                    orgId,
                    quote?.Route.Model,
                    prepared.InputChars,
                    planner.MaxOutputTokens(prepared.Spec),
                    cancellationToken)
                .ConfigureAwait(false))
        {
            return (null, GenerationErrors.CreditExhausted());
        }

        return quote is null
            ? (null, GenerationErrors.Unavailable("routing_unconfigured"))
            : (new Plan(prepared, quote), null);
    }

    private static Error AccessError(AuthoringLlmRefusal refusal) => refusal switch
    {
        AuthoringLlmRefusal.NotOptedIn => GenerationErrors.ProviderNotApproved(),
        _ => GenerationErrors.HealingUnavailable(),
    };

    private async Task<Result<GenerationCreateResponse>> WriteAsync(
        Guid orgId,
        StartGenerationCommand command,
        Plan plan,
        string requestHash,
        Guid? actor,
        CancellationToken cancellationToken)
    {
        var (spec, source, settings, _, _, _, _) = plan.Prepared;
        var id = Guid.CreateVersion7();
        try
        {
            await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);
            var inserted = await db.ScalarAsync<Guid?>(
                AuthoringGenerationSql.Insert,
                new
                {
                    id,
                    org_id = orgId,
                    project_id = command.ProjectId,
                    action = spec.Action,
                    intake_ids = new JsonArray(
                        [.. source.IntakeIds.Select(intake => (JsonNode?)intake.ToString("D", CultureInfo.InvariantCulture))])
                        .ToJsonString(),
                    input_refs = source.InputRefsJson,
                    ai_settings_ref = SettingsPinOf(settings).ToJson().ToJsonString(),
                    role_profile_ref = plan.Prepared.RoleProfileRefJson,
                    output_kind = spec.OutputKind,
                    output_schema_version = spec.OutputSchemaVersion,
                    prompt_version = spec.PromptVersion,
                    model_tier = plan.Quote.Route.Tier,
                    model = plan.Quote.Route.Model,
                    input_hash = source.InputHash,
                    cache_key = plan.Quote.CacheKey,
                    idempotency_key = command.IdempotencyKey!,
                    request_hash = requestHash,
                    requested_by = actor,
                },
                cancellationToken).ConfigureAwait(false);

            if (inserted is null)
            {
                return await LostRaceAsync(orgId, command, requestHash, cancellationToken).ConfigureAwait(false);
            }

            if (await RecordUsesAsync(orgId, command.ProjectId, id, plan.Prepared, cancellationToken).ConfigureAwait(false)
                is { } conflict)
            {
                return Result.Failure<GenerationCreateResponse>(conflict);
            }

            await GenerationRunTask.EnqueueAsync(outbox, id, cancellationToken).ConfigureAwait(false);
        }
        catch (Npgsql.PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return Result.Failure<GenerationCreateResponse>(AuthoringErrors.Unavailable());
        }

        var hit = plan.Quote.CacheHit;
        return Result.Success(
            new GenerationCreateResponse(
                id,
                "queued",
                plan.Quote.Route.Tier,
                hit,
                Cost(hit, plan.Quote.Route.Model, plan.Prepared.InputChars, spec)),
            StatusCodes.Status202Accepted);
    }

    // In the transaction that records the run, so a run never exists without its pins.
    private async Task<Error?> RecordUsesAsync(
        Guid orgId,
        Guid projectId,
        Guid generationId,
        PreparedGeneration prepared,
        CancellationToken cancellationToken)
    {
        var error = await uses.RecordSettingsAsync(
            orgId, projectId, generationId, SettingsPinOf(prepared.Settings), cancellationToken).ConfigureAwait(false);
        return error is not null || prepared.Profile is not { } profile
            ? error
            : await uses.RecordProfileAsync(
                orgId, projectId, generationId, profile.Pin, prepared.RunNote, prepared.RunNoteHash, cancellationToken)
                .ConfigureAwait(false);
    }

    private static SettingsPin SettingsPinOf(AiSettingsView view) => new(
        view.SettingsId,
        view.VersionNo,
        view.ContentHash,
        view.Source,
        view.Template?.Code,
        view.Template?.Version);

    private async Task<Result<GenerationCreateResponse>> LostRaceAsync(
        Guid orgId,
        StartGenerationCommand command,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var existing = await db.QuerySingleOrDefaultAsync<AuthoringGenerationSql.ReplayRow>(
            AuthoringGenerationSql.ByKey,
            new { org_id = orgId, project_id = command.ProjectId, idempotency_key = command.IdempotencyKey! },
            cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return Result.Failure<GenerationCreateResponse>(AuthoringErrors.Unavailable());
        }

        if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
        {
            return Result.Failure<GenerationCreateResponse>(
                Error.Conflict(ApiErrorCode.IdempotencyConflict, "this idempotency key was used for a different request"));
        }

        return Result.Success(Receipt(command, existing), StatusCodes.Status202Accepted);
    }
}
