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
/// <param name="RoleProfileSource">The source the caller named for the profile (<c>custom</c> or <c>seed</c>); it must match what the id resolves to.</param>
/// <param name="RequestError">A shape error the route found in the body, answered after the project checks and before the preflight.</param>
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
    Error? RequestError = null) : ICommand<Result<GenerationCreateResponse>>;

/// <summary>The queued generation the start answers with.</summary>
/// <param name="GenerationId">The generation id.</param>
/// <param name="State">The row's current state.</param>
/// <param name="ModelTier">The routed model tier.</param>
/// <param name="CacheHit">Whether the cache reader reports a recorded answer.</param>
/// <param name="CreditCostMicro">What one call holds before it is sent, as the gateway reports it.</param>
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
    IAuditTrail audit) : ICommandHandler<StartGenerationCommand, Result<GenerationCreateResponse>>
{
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
        if (GenerationErrors.ActionError(command.Action) is { } actionError)
        {
            return actionError;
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

        if (command.RoleProfileId is null || command.RoleProfileId == Guid.Empty || string.IsNullOrWhiteSpace(command.RoleProfileSource))
        {
            return GenerationErrors.Invalid("/role_profile_ref", "required", "a role profile reference is required");
        }

        if (command.RoleProfileSource is not (RoleProfilePin.CustomSource or RoleProfilePin.SeedSource))
        {
            return GenerationErrors.Invalid("/role_profile_ref", "invalid", "the profile source must be custom or seed");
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
            ["role_profile_ref"] = new JsonObject
            {
                ["profile_id"] = command.RoleProfileId?.ToString("D", CultureInfo.InvariantCulture),
                ["version_no"] = command.RoleProfileVersionNo,
                ["source"] = command.RoleProfileSource,
            },
            ["run_note"] = command.RunNote,
        };

        return CanonicalHash.Compute(canonical.ToJsonString());
    }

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

        return Result.Success(Receipt(existing), StatusCodes.Status202Accepted);
    }

    private GenerationCreateResponse Receipt(AuthoringGenerationSql.ReplayRow row) =>
        new(row.Id, row.State, row.ModelTier, row.CacheHit, gateway.CallReserveMicro());

    private async Task<(StartGenerationPlan? Plan, Result<GenerationCreateResponse>? Response)> PlanAsync(
        Guid orgId,
        StartGenerationCommand command,
        CancellationToken cancellationToken)
    {
        var intake = await ReadIntakeAsync(orgId, command, cancellationToken).ConfigureAwait(false);
        if (intake.Error is not null)
        {
            return (null, Result.Failure<GenerationCreateResponse>(intake.Error));
        }

        var settings = await inputs.EffectiveSettingsAsync(orgId, command.ProjectId, cancellationToken).ConfigureAwait(false);
        if (settings is null)
        {
            return (null, Result.Failure<GenerationCreateResponse>(AuthoringRules.ProjectNotFound));
        }

        var profile = await inputs.ResolveProfileAsync(
            orgId, command.ProjectId, command.RoleProfileId!.Value, command.RoleProfileVersionNo,
            GenerationRunTask.ChecklistOutputKind, cancellationToken).ConfigureAwait(false);

        var intakeText = intake.Row!.Text!;
        if (profile.Profile is null)
        {
            if (intakeText.Length > AuthoringLlmLimits.MaxTotalChars)
            {
                return (null, Result.Failure<GenerationCreateResponse>(Oversized()));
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
                return (null, Result.Failure<GenerationCreateResponse>(Oversized()));
            }
        }

        if (await gateway.CheckAccessAsync(command.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return (null, Result.Failure<GenerationCreateResponse>(AccessError(refusal)));
        }

        if ((profile.Refusal ?? GenerationErrors.ProfileSourceMismatch(command.RoleProfileSource, profile.Profile?.Pin)) is { } profileRefusal)
        {
            return (null, Result.Failure<GenerationCreateResponse>(profileRefusal));
        }

        if (!await gateway.HasCreditAsync(orgId, cancellationToken).ConfigureAwait(false))
        {
            return (null, Result.Failure<GenerationCreateResponse>(GenerationErrors.CreditExhausted()));
        }

        var inputCodePoints = GenerationEnvelopeBuilder.CountCodePoints(intakeText);
        if (routing.Resolve(GenerationRunTask.ChecklistAction, inputCodePoints, 1) is not { } route)
        {
            return (null, Result.Failure<GenerationCreateResponse>(GenerationErrors.Unavailable("routing_unconfigured")));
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

    private async Task<Result<GenerationCreateResponse>> WriteAsync(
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
            return Result.Failure<GenerationCreateResponse>(AuthoringErrors.Unavailable());
        }

        var cacheHit = await cache.ContainsAsync(command.ProjectId, plan.CacheKey, cancellationToken).ConfigureAwait(false);
        return Result.Success(
            new GenerationCreateResponse(plan.Id, "queued", plan.Route.Tier, cacheHit, gateway.CallReserveMicro()),
            StatusCodes.Status202Accepted);
    }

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

        return Result.Success(Receipt(existing), StatusCodes.Status202Accepted);
    }
}
