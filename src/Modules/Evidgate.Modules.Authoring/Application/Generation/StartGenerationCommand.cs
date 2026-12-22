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
/// Asks for one checklist generation from a ready intake. The request is validated, replayed by its idempotency key,
/// checked read-only in the preflight order, then the row is queued and its run task enqueued in one transaction.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Action">The requested generation action; only <c>checklist</c> is accepted.</param>
/// <param name="IntakeId">The ready intake the checklist is generated from.</param>
/// <param name="FeatureNodeId">An optional target node that must equal the intake's own.</param>
/// <param name="RoleProfileId">The custom role profile or seed template id.</param>
/// <param name="RoleProfileVersionNo">The requested profile version, or null for the current one.</param>
/// <param name="RunNote">A caller note; refused in this lane.</param>
/// <param name="IdempotencyKey">The client's idempotency key.</param>
internal sealed record StartGenerationCommand(
    Guid ProjectId,
    string? Action,
    Guid? IntakeId,
    Guid? FeatureNodeId,
    Guid? RoleProfileId,
    int? RoleProfileVersionNo,
    string? RunNote,
    string? IdempotencyKey) : ICommand<Result<StartGenerationResponse>>;

/// <summary>The queued generation the start answers with.</summary>
/// <param name="GenerationId">The generation id.</param>
/// <param name="State">The row's current state.</param>
/// <param name="ModelTier">The routed model tier.</param>
/// <param name="CacheHit">Whether the cache reader reports a recorded answer.</param>
internal sealed record StartGenerationResponse(Guid GenerationId, string State, string ModelTier, bool CacheHit);

/// <summary>Handler of <see cref="StartGenerationCommand"/>: read-only preflight, then one queued row and its task.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, for the requesting membership.</param>
/// <param name="tenant">The request's tenant context, for the project scope check.</param>
/// <param name="inputs">The settings and role profile reader.</param>
/// <param name="gateway">The LLM gateway seam, for the access and credit preflight.</param>
/// <param name="routing">The one routing resolver.</param>
/// <param name="cache">The cache read seam.</param>
/// <param name="outbox">The outbox the run task is written to.</param>
/// <param name="audit">The audit trail; the start suppresses its entry because the run records the batch once.</param>
[AuditedAction("authoring.generation.create")]
[Permission(Permissions.Authoring.Generate)]
internal sealed class StartGenerationCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    GenerationInputReader inputs,
    IAuthoringLlmGateway gateway,
    GenerationRouting routing,
    IGenerationCacheReader cache,
    IOutboxWriter outbox,
    IAuditTrail audit) : ICommandHandler<StartGenerationCommand, Result<StartGenerationResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<StartGenerationResponse>> Handle(
        StartGenerationCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(StartGenerationCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<StartGenerationResponse>(scopeError);
        }

        var orgId = scopes.Require().OrgId;
        if (await AuthoringProjectProbe.MissingAsync(db, orgId, command.ProjectId, cancellationToken).ConfigureAwait(false) is { } missing)
        {
            return Result.Failure<StartGenerationResponse>(missing);
        }

        if (Validate(command) is { } validation)
        {
            return Result.Failure<StartGenerationResponse>(validation);
        }

        var requestHash = RequestHash(command);
        var actor = await ManualCaseActor.MembershipIdAsync(db, principals, orgId, cancellationToken).ConfigureAwait(false);

        if (await ReplayAsync(orgId, command, requestHash, cancellationToken).ConfigureAwait(false) is { } replay)
        {
            audit.Suppress();
            return replay;
        }

        var planned = await PlanAsync(orgId, command, cancellationToken).ConfigureAwait(false);
        if (planned.Response is not null)
        {
            return planned.Response;
        }

        var plan = planned.Plan!;
        var response = await WriteAsync(orgId, command, plan, requestHash, actor, cancellationToken).ConfigureAwait(false);
        audit.Suppress();
        return response;
    }

    private static Error? Validate(StartGenerationCommand command)
    {
        if (!string.Equals(command.Action, GenerationRunTask.ChecklistAction, StringComparison.Ordinal))
        {
            return GenerationErrors.Invalid("/action", "action_not_supported", "only the checklist action is accepted");
        }

        if (command.RunNote is not null)
        {
            return GenerationErrors.Invalid("/run_note", "not_supported", "a run note is not supported");
        }

        if (string.IsNullOrWhiteSpace(command.IdempotencyKey))
        {
            return GenerationErrors.Invalid("/idempotency_key", "required", "an idempotency key is required");
        }

        if (command.IdempotencyKey.Length > 200)
        {
            return GenerationErrors.Invalid("/idempotency_key", "too_long", "the idempotency key is too long");
        }

        if (command.IntakeId is null || command.IntakeId == Guid.Empty)
        {
            return GenerationErrors.Invalid("/intake_id", "required", "an intake id is required");
        }

        if (command.RoleProfileId is null || command.RoleProfileId == Guid.Empty)
        {
            return GenerationErrors.Invalid("/role_profile_ref", "required", "a role profile reference is required");
        }

        return null;
    }

    private static string RequestHash(StartGenerationCommand command)
    {
        var canonical = new JsonObject
        {
            ["action"] = command.Action,
            ["intake_id"] = command.IntakeId?.ToString("D", CultureInfo.InvariantCulture),
            ["feature_node_id"] = command.FeatureNodeId?.ToString("D", CultureInfo.InvariantCulture),
            ["role_profile_id"] = command.RoleProfileId?.ToString("D", CultureInfo.InvariantCulture),
            ["role_profile_version_no"] = command.RoleProfileVersionNo,
            ["run_note"] = command.RunNote,
        };

        return CanonicalHash.Compute(canonical.ToJsonString());
    }

    private async Task<Result<StartGenerationResponse>?> ReplayAsync(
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
            return Result.Failure<StartGenerationResponse>(
                Error.Conflict(ApiErrorCode.IdempotencyConflict, "this idempotency key was used for a different request"));
        }

        return Result.Success(
            new StartGenerationResponse(existing.Id, existing.State, existing.ModelTier, existing.CacheHit),
            StatusCodes.Status202Accepted);
    }

    private async Task<(StartGenerationPlan? Plan, Result<StartGenerationResponse>? Response)> PlanAsync(
        Guid orgId,
        StartGenerationCommand command,
        CancellationToken cancellationToken)
    {
        var intake = await ReadIntakeAsync(orgId, command, cancellationToken).ConfigureAwait(false);
        if (intake.Error is not null)
        {
            return (null, Result.Failure<StartGenerationResponse>(intake.Error));
        }

        var settings = await inputs.EffectiveSettingsAsync(orgId, command.ProjectId, cancellationToken).ConfigureAwait(false);
        if (settings is null)
        {
            return (null, Result.Failure<StartGenerationResponse>(AuthoringRules.ProjectNotFound));
        }

        var profile = await inputs.ResolveProfileAsync(
            orgId, command.ProjectId, command.RoleProfileId!.Value, command.RoleProfileVersionNo,
            GenerationRunTask.ChecklistOutputKind, cancellationToken).ConfigureAwait(false);

        var intakeText = intake.Row!.Text!;
        if (profile.Profile is null)
        {
            if (intakeText.Length > AuthoringLlmLimits.MaxTotalChars)
            {
                return (null, Result.Failure<StartGenerationResponse>(Oversized()));
            }
        }
        else
        {
            var settingsText = GenerationEnvelopeBuilder.PromptText(settings.Settings.ToJson());
            var profileText = GenerationEnvelopeBuilder.PromptText(profile.Profile.Document.ToJson());
            var envelope = GenerationEnvelopeBuilder.Build(
                command.IntakeId!.Value, intakeText, settingsText, profileText, intake.NodeTitle);
            if (!GenerationEnvelopeBuilder.Fits(envelope))
            {
                return (null, Result.Failure<StartGenerationResponse>(Oversized()));
            }
        }

        if (await gateway.CheckAccessAsync(command.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return (null, Result.Failure<StartGenerationResponse>(AccessError(refusal)));
        }

        if (profile.Refusal is not null)
        {
            return (null, Result.Failure<StartGenerationResponse>(profile.Refusal));
        }

        if (!await gateway.HasCreditAsync(orgId, cancellationToken).ConfigureAwait(false))
        {
            return (null, Result.Failure<StartGenerationResponse>(GenerationErrors.CreditExhausted()));
        }

        var inputCodePoints = GenerationEnvelopeBuilder.CountCodePoints(intakeText);
        if (routing.Resolve(GenerationRunTask.ChecklistAction, inputCodePoints, 1) is not { } route)
        {
            return (null, Result.Failure<StartGenerationResponse>(GenerationErrors.Unavailable("routing_unconfigured")));
        }

        var plan = BuildPlan(command, intake.Row, intake.NodeId, settings, profile.Profile!, route);
        return (plan, null);
    }

    private static Error Oversized() =>
        GenerationErrors.Invalid("/intake_id", "input_too_large", "the input exceeds the generation size limit");

    private static Error AccessError(AuthoringLlmRefusal refusal) => refusal switch
    {
        AuthoringLlmRefusal.ProviderDisabled or AuthoringLlmRefusal.KillSwitch => GenerationErrors.HealingUnavailable(),
        AuthoringLlmRefusal.NotOptedIn => GenerationErrors.ProviderNotApproved(),
        _ => GenerationErrors.HealingUnavailable(),
    };

    private async Task<(AuthoringGenerationSql.StartIntakeRow? Row, Guid NodeId, string NodeTitle, Error? Error)> ReadIntakeAsync(
        Guid orgId,
        StartGenerationCommand command,
        CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<AuthoringGenerationSql.StartIntakeRow>(
            AuthoringGenerationSql.IntakeForStart,
            new { org_id = orgId, project_id = command.ProjectId, id = command.IntakeId!.Value },
            cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            return (null, Guid.Empty, string.Empty, GenerationErrors.Invalid("/intake_id", "input_not_found", "no intake with that id is visible in this project"));
        }

        if (string.Equals(row.Kind, "image", StringComparison.Ordinal))
        {
            return (null, Guid.Empty, string.Empty, GenerationErrors.Invalid("/intake_id", "image_input_not_supported", "an image intake cannot be generated from"));
        }

        if (!string.Equals(row.State, "ready", StringComparison.Ordinal) || string.IsNullOrEmpty(row.Text) || row.TextHash is null)
        {
            return (null, Guid.Empty, string.Empty, GenerationErrors.Invalid("/intake_id", "input_state_invalid", "the intake has no extracted text yet"));
        }

        if (command.FeatureNodeId is { } requested && row.FeatureNodeId is { } intakeNode
            && requested != intakeNode)
        {
            return (null, Guid.Empty, string.Empty, GenerationErrors.Invalid("/feature_node_id", "feature_node_mismatch", "the feature node must equal the intake's"));
        }

        var nodeId = row.FeatureNodeId ?? command.FeatureNodeId;
        if (nodeId is null)
        {
            return (null, Guid.Empty, string.Empty, GenerationErrors.Invalid("/feature_node_id", "required", "a feature node is required"));
        }

        var live = await db.QuerySingleOrDefaultAsync<AuthoringGenerationSql.LiveNodeRow>(
            AuthoringGenerationSql.LiveNode,
            new { org_id = orgId, project_id = command.ProjectId, id = nodeId.Value },
            cancellationToken).ConfigureAwait(false);
        if (live is null)
        {
            return (null, Guid.Empty, string.Empty, GenerationErrors.Invalid("/feature_node_id", "feature_node_not_found", "no live feature node with that id is visible in this project"));
        }

        // Refused here: the writer would refuse the drafts only after the call is paid for.
        if (!FeatureNodeKinds.ItemParentKinds.Contains(live.Kind, StringComparer.Ordinal))
        {
            return (null, Guid.Empty, string.Empty, GenerationErrors.Invalid("/feature_node_id", "parent_kind_invalid", "checklist items attach to a category or sub-category node"));
        }

        return (row, nodeId.Value, live.Title, null);
    }

    private StartGenerationPlan BuildPlan(
        StartGenerationCommand command,
        AuthoringGenerationSql.StartIntakeRow intake,
        Guid nodeId,
        AiSettingsView settings,
        ResolvedProfile profile,
        GenerationRoute route)
    {
        var intakeId = command.IntakeId!.Value;
        var textHash = intake.TextHash!;
        var inputRefs = new JsonObject
        {
            ["feature_node_id"] = nodeId.ToString("D", CultureInfo.InvariantCulture),
            ["intake_id"] = intakeId.ToString("D", CultureInfo.InvariantCulture),
            ["text_hash"] = textHash,
        };
        var inputRefsText = inputRefs.ToJsonString();
        var inputHash = CanonicalHash.Compute(inputRefsText);
        var runNoteHash = CanonicalHash.Compute("null");
        var settingsPin = SettingsPinOf(settings);
        var cacheKey = GenerationCacheKey.Compute(
            scopes.Require().OrgId,
            command.ProjectId,
            new GenerationCacheKeyParts(
                inputHash,
                settings.ContentHash,
                profile.Pin.ContentHash,
                runNoteHash,
                GenerationRunTask.ChecklistAction,
                GenerationRunTask.ChecklistOutputKind,
                ChecklistGenerationOutput.SchemaKey,
                GenerationRunTask.ChecklistPromptVersion,
                route.Model));
        var intakeIds = new JsonArray(intakeId.ToString("D", CultureInfo.InvariantCulture)).ToJsonString();
        return new StartGenerationPlan(
            Guid.CreateVersion7(),
            intakeIds,
            inputRefsText,
            inputHash,
            cacheKey,
            settingsPin.ToJson().ToJsonString(),
            profile.Pin.ToJson().ToJsonString(),
            route,
            nodeId,
            intakeId,
            textHash);
    }

    private static SettingsPin SettingsPinOf(AiSettingsView view) => new(
        view.SettingsId,
        view.VersionNo,
        view.ContentHash,
        view.Source,
        view.Template?.Code,
        view.Template?.Version);

    private async Task<Result<StartGenerationResponse>> WriteAsync(
        Guid orgId,
        StartGenerationCommand command,
        StartGenerationPlan plan,
        string requestHash,
        Guid? actor,
        CancellationToken cancellationToken)
    {
        try
        {
            await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);
            var inserted = await db.ScalarAsync<Guid?>(
                AuthoringGenerationSql.Insert,
                new
                {
                    id = plan.Id,
                    org_id = orgId,
                    project_id = command.ProjectId,
                    action = GenerationRunTask.ChecklistAction,
                    intake_ids = plan.IntakeIdsJson,
                    input_refs = plan.InputRefsJson,
                    ai_settings_ref = plan.SettingsRefJson,
                    role_profile_ref = plan.ProfileRefJson,
                    output_kind = GenerationRunTask.ChecklistOutputKind,
                    output_schema_version = ChecklistGenerationOutput.SchemaKey,
                    prompt_version = GenerationRunTask.ChecklistPromptVersion,
                    model_tier = plan.Route.Tier,
                    model = plan.Route.Model,
                    input_hash = plan.InputHash,
                    cache_key = plan.CacheKey,
                    idempotency_key = command.IdempotencyKey!,
                    request_hash = requestHash,
                    requested_by = actor,
                },
                cancellationToken).ConfigureAwait(false);

            if (inserted is null)
            {
                return await LostRaceAsync(orgId, command, requestHash, cancellationToken).ConfigureAwait(false);
            }

            await GenerationRunTask.EnqueueAsync(outbox, plan.Id, cancellationToken).ConfigureAwait(false);
        }
        catch (Npgsql.PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return Result.Failure<StartGenerationResponse>(AuthoringErrors.Unavailable());
        }

        var cacheHit = await cache.ContainsAsync(command.ProjectId, plan.CacheKey, cancellationToken).ConfigureAwait(false);
        return Result.Success(
            new StartGenerationResponse(plan.Id, "queued", plan.Route.Tier, cacheHit),
            StatusCodes.Status202Accepted);
    }

    private async Task<Result<StartGenerationResponse>> LostRaceAsync(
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
            return Result.Failure<StartGenerationResponse>(AuthoringErrors.Unavailable());
        }

        if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
        {
            return Result.Failure<StartGenerationResponse>(
                Error.Conflict(ApiErrorCode.IdempotencyConflict, "this idempotency key was used for a different request"));
        }

        return Result.Success(
            new StartGenerationResponse(existing.Id, existing.State, existing.ModelTier, existing.CacheHit),
            StatusCodes.Status202Accepted);
    }
}

/// <summary>What the start writes into the queued row.</summary>
/// <param name="Id">The new generation id.</param>
/// <param name="IntakeIdsJson">The intake ids array as JSON.</param>
/// <param name="InputRefsJson">The input references as JSON.</param>
/// <param name="InputHash">The digest of the inputs.</param>
/// <param name="CacheKey">The cache identity.</param>
/// <param name="SettingsRefJson">The pinned settings snapshot as JSON.</param>
/// <param name="ProfileRefJson">The pinned role profile snapshot as JSON.</param>
/// <param name="Route">The routed tier and model.</param>
/// <param name="NodeId">The target node.</param>
/// <param name="IntakeId">The intake.</param>
/// <param name="TextHash">The digest of the intake text.</param>
internal sealed record StartGenerationPlan(
    Guid Id,
    string IntakeIdsJson,
    string InputRefsJson,
    string InputHash,
    string CacheKey,
    string SettingsRefJson,
    string ProfileRefJson,
    GenerationRoute Route,
    Guid NodeId,
    Guid IntakeId,
    string TextHash);
