using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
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
/// Makes an approved script active on its green runs (route 8): refreshes the stability, then answers the state
/// the policy allows, the missing evidence as 409, or a stale <c>If-Match</c> as 412.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ScriptId">The generated script from the route.</param>
/// <param name="IfMatch">The raw <c>If-Match</c> header value: the script version the caller read.</param>
/// <param name="Body">The parsed request body, which carries no fields.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record ActivateGeneratedScriptCommand(
    Guid ProjectId,
    Guid ScriptId,
    string IfMatch,
    JsonElement Body,
    string IdempotencyKey) : ICommand<Result<ScriptStateResponse>>, IIdempotentCommand;

/// <summary>Handler of <see cref="ActivateGeneratedScriptCommand"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="audit">The audit trail; a state change records one entry and a no-op suppresses it.</param>
/// <param name="stability">The stability evaluation.</param>
[AuditedAction("authoring.script.activate")]
[Permission(Permissions.Script.Generate)]
internal sealed class ActivateGeneratedScriptCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit,
    ScriptStabilityEvaluator stability)
    : ICommandHandler<ActivateGeneratedScriptCommand, Result<ScriptStateResponse>>
{
    private const int GreensLimit = 3;

    /// <inheritdoc />
    public async ValueTask<Result<ScriptStateResponse>> Handle(
        ActivateGeneratedScriptCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ActivateGeneratedScriptCommand));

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

        if (ScriptStabilityBody.EmptyObject(command.Body) is { } bodyError)
        {
            return Result.Failure<ScriptStateResponse>(bodyError);
        }

        if (AuthoringRequestScope.IfMatchVersion(command.IfMatch, out var expectedVersion) is { } ifMatchError)
        {
            return Result.Failure<ScriptStateResponse>(ifMatchError);
        }

        var outcome = await stability.RefreshAsync(command.ProjectId, command.ScriptId, cancellationToken).ConfigureAwait(false);
        if (outcome is null)
        {
            return Result.Failure<ScriptStateResponse>(Error.NotFound("the generated script does not exist in this project"));
        }

        if (outcome.PreviousVersion != expectedVersion)
        {
            return Result.Failure<ScriptStateResponse>(AuthoringRequestScope.Stale("generated script", outcome.PreviousVersion));
        }

        if (string.Equals(outcome.State, State.Retired, StringComparison.Ordinal))
        {
            return Result.Failure<ScriptStateResponse>(AuthoringErrors.InvalidTransition("a retired script cannot be activated"));
        }

        if (!string.Equals(outcome.State, State.Active, StringComparison.Ordinal))
        {
            return Result.Failure<ScriptStateResponse>(Insufficient(outcome));
        }

        var changed = !string.Equals(outcome.PreviousState, State.Active, StringComparison.Ordinal);
        if (changed)
        {
            audit.Describe(new AuditObject(
                "generated_script",
                command.ScriptId.ToString("D"),
                Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["from_state"] = outcome.PreviousState,
                    ["to_state"] = outcome.State,
                    ["signal"] = outcome.Signal,
                    ["greens"] = outcome.Greens.ToString(CultureInfo.InvariantCulture),
                    ["unbound_count"] = outcome.UnboundCount.ToString(CultureInfo.InvariantCulture),
                },
                ProjectId: command.ProjectId));
        }
        else
        {
            audit.Suppress();
        }

        return Result.Success(new ScriptStateResponse(outcome.State, changed));
    }

    /// <summary>The 409 of a script the policy keeps below active, naming the first missing condition.</summary>
    private static Error Insufficient(ScriptStabilityOutcome outcome)
    {
        var reason = !outcome.Approved ? "approval_missing"
            : outcome.UnboundCount > 0 ? "unbound_steps"
            : string.Equals(outcome.Signal, Signal.NoEvidence, StringComparison.Ordinal) ? "no_counted_runs"
            : "green_runs_missing";

        return new Error(
            ApiErrorCode.StabilityInsufficient,
            "the script does not yet have three green runs of one build on the first attempt",
            409,
            Retryable: false,
            Details: [new ErrorDetail("/stability", reason, Limit: GreensLimit, Actual: outcome.Greens)]);
    }
}
