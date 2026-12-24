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
using static Evidgate.Modules.Authoring.Domain.ScriptStabilityVocabulary;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>
/// Retires a flaky script for good (route 9): locks the script row, moves only a flaky one and answers a retired
/// one as an unchanged success. No <c>If-Match</c>; the retired state is terminal.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ScriptId">The generated script from the route.</param>
/// <param name="Body">The parsed request body carrying <c>reason</c>.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record RetireGeneratedScriptCommand(
    Guid ProjectId,
    Guid ScriptId,
    JsonElement Body,
    string IdempotencyKey) : ICommand<Result<ScriptStateResponse>>, IIdempotentCommand;

/// <summary>Handler of <see cref="RetireGeneratedScriptCommand"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="audit">The audit trail; a state change records one entry and a replay suppresses it.</param>
[AuditedAction("authoring.script.retire")]
[Permission(Permissions.Script.Generate)]
internal sealed class RetireGeneratedScriptCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit)
    : ICommandHandler<RetireGeneratedScriptCommand, Result<ScriptStateResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ScriptStateResponse>> Handle(
        RetireGeneratedScriptCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(RetireGeneratedScriptCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ScriptStateResponse>(scopeError);
        }

        var orgId = scopes.Require().OrgId;
        if (await db.ScalarAsync<int?>(AuthoringManualCaseReadSql.ProjectExists, new { project_id = command.ProjectId }, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            return Result.Failure<ScriptStateResponse>(AuthoringRules.ProjectNotFound);
        }

        if (ScriptStabilityBody.RetireReason(command.Body, out var reason) is { } bodyError)
        {
            return Result.Failure<ScriptStateResponse>(bodyError);
        }

        var key = new { org_id = orgId, project_id = command.ProjectId, script_id = command.ScriptId };
        var script = await db.QuerySingleOrDefaultAsync<ScriptStabilityScriptRow>(
            ScriptStabilitySql.ScriptForNoKeyUpdate, key, cancellationToken).ConfigureAwait(false);
        if (script is null)
        {
            return Result.Failure<ScriptStateResponse>(Error.NotFound("the generated script does not exist in this project"));
        }

        if (string.Equals(script.State, State.Retired, StringComparison.Ordinal))
        {
            audit.Suppress();

            return Result.Success(new ScriptStateResponse(State.Retired, false));
        }

        if (!string.Equals(script.State, State.Flaky, StringComparison.Ordinal))
        {
            return Result.Failure<ScriptStateResponse>(AuthoringErrors.InvalidTransition("only a flaky script can be retired"));
        }

        var version = await db.QuerySingleOrDefaultAsync<int>(
            ScriptStabilitySql.Retire,
            new { org_id = orgId, project_id = command.ProjectId, script_id = command.ScriptId, reason },
            cancellationToken).ConfigureAwait(false);
        if (version == 0)
        {
            throw new InvalidOperationException("the locked flaky script disappeared before it was retired");
        }

        audit.Describe(new AuditObject(
            "generated_script",
            command.ScriptId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["from_state"] = State.Flaky,
                ["to_state"] = State.Retired,
                ["reason"] = reason,
            },
            ProjectId: command.ProjectId));

        return Result.Success(new ScriptStateResponse(State.Retired, true));
    }
}
