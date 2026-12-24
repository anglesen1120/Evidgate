using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>
/// Recomputes one script's stability from its finished pinned runs (route 7): records what each run showed and
/// applies the run policy. Session only; the body is <c>{}</c>.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ScriptId">The generated script from the route.</param>
/// <param name="Body">The parsed request body, which carries no fields.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record CheckScriptStabilityCommand(
    Guid ProjectId,
    Guid ScriptId,
    JsonElement Body,
    string IdempotencyKey) : ICommand<Result<ScriptStabilityCheckResponse>>, IIdempotentCommand;

/// <summary>Handler of <see cref="CheckScriptStabilityCommand"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="audit">The audit trail; every successful check records one entry.</param>
/// <param name="stability">The stability evaluation and read.</param>
[AuditedAction("authoring.script.stability")]
[Permission(Permissions.Script.Generate)]
internal sealed class CheckScriptStabilityCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit,
    ScriptStabilityEvaluator stability)
    : ICommandHandler<CheckScriptStabilityCommand, Result<ScriptStabilityCheckResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ScriptStabilityCheckResponse>> Handle(
        CheckScriptStabilityCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(CheckScriptStabilityCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ScriptStabilityCheckResponse>(scopeError);
        }

        var orgId = scopes.Require().OrgId;
        if (await db.ScalarAsync<int?>(AuthoringManualCaseReadSql.ProjectExists, new { project_id = command.ProjectId }, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            return Result.Failure<ScriptStabilityCheckResponse>(AuthoringRules.ProjectNotFound);
        }

        if (ScriptStabilityBody.EmptyObject(command.Body) is { } bodyError)
        {
            return Result.Failure<ScriptStabilityCheckResponse>(bodyError);
        }

        var outcome = await stability.RefreshAsync(command.ProjectId, command.ScriptId, cancellationToken).ConfigureAwait(false);
        if (outcome is null)
        {
            return Result.Failure<ScriptStabilityCheckResponse>(
                Error.NotFound("the generated script does not exist in this project"));
        }

        var detail = await stability.DetailAsync(command.ScriptId, cancellationToken).ConfigureAwait(false);
        audit.Describe(new AuditObject(
            "generated_script",
            command.ScriptId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["from_state"] = outcome.PreviousState,
                ["to_state"] = outcome.State,
                ["signal"] = outcome.Signal,
                ["greens"] = outcome.Greens.ToString(CultureInfo.InvariantCulture),
                ["projected"] = outcome.Projected.ToString(CultureInfo.InvariantCulture),
            },
            ProjectId: command.ProjectId));

        return Result.Success(new ScriptStabilityCheckResponse(
            outcome.State,
            !string.Equals(outcome.State, outcome.PreviousState, StringComparison.Ordinal),
            detail.Signal,
            detail.Runs));
    }
}
