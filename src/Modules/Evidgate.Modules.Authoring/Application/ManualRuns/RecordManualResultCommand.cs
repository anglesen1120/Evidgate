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
using Evidgate.Modules.Authoring.Infrastructure.ManualRuns;
using Mediator;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Authoring.Application.ManualRuns;

/// <summary>Appends one result to a pinned case of a manual run (<c>POST /v1/manual-runs/{r}/results</c>).</summary>
/// <param name="RunId">The run from the route.</param>
/// <param name="Body">The strict JSON object the route read; the handler validates its members.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>, required by the C2 envelope.</param>
internal sealed record RecordManualResultCommand(Guid RunId, JsonElement Body, string IdempotencyKey)
    : ICommand<Result<ManualResultDto>>, IIdempotentCommand;

/// <summary>
/// Handler of <see cref="RecordManualResultCommand"/>: a signed-in member appends a result to one pinned case of an
/// open run. The run row is locked before its state is read, so a concurrent close either wins (this append is refused
/// <c>manual_run_closed</c>) or waits (this append lands first), never a result on a closed run.
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, who must be a member.</param>
/// <param name="tenant">The request's own tenant context, whose project must be the run's when set.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("authoring.manual_run.result.append")]
[Permission(Permissions.ManualRun.Write)]
internal sealed class RecordManualResultCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit) : ICommandHandler<RecordManualResultCommand, Result<ManualResultDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ManualResultDto>> Handle(
        RecordManualResultCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(RecordManualResultCommand));

        ArgumentNullException.ThrowIfNull(command);

        // A service credential or an operator has no membership to record as executed_by.
        if (principals.Current is not { Kind: PrincipalKind.Member })
        {
            return Result.Failure<ManualResultDto>(Error.Forbidden("recording a manual result needs a signed-in member"));
        }

        if (ManualResultBody.ParseResult(command.Body, out var request) is { } invalid)
        {
            return Result.Failure<ManualResultDto>(invalid);
        }

        var orgId = scopes.Require().OrgId;
        var locked = await db.QuerySingleOrDefaultAsync<ManualRunLockRow>(
            ManualRunLockSql.LockRun,
            new { run_id = command.RunId, org_id = orgId },
            cancellationToken).ConfigureAwait(false);
        if (locked is null)
        {
            return Result.Failure<ManualResultDto>(ManualRunErrors.NotFound);
        }

        if (AuthoringRules.Project(locked.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ManualResultDto>(scopeError);
        }

        if (locked.State != ManualRunStates.Open)
        {
            return Result.Failure<ManualResultDto>(ManualRunErrors.Closed);
        }

        var executedBy = await AuthoringRequestScope.ActorMembershipAsync(db, orgId, principals, cancellationToken)
            .ConfigureAwait(false);
        if (executedBy is not { } memberId)
        {
            return Result.Failure<ManualResultDto>(Error.Forbidden("recording a manual result needs an active membership"));
        }

        return await AppendAsync(orgId, command.RunId, locked.ProjectId, memberId, request, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Inserts the next result of the case under the held run lock and describes it in the audit trail.</summary>
    private async ValueTask<Result<ManualResultDto>> AppendAsync(
        Guid orgId,
        Guid runId,
        Guid projectId,
        Guid memberId,
        ManualResultRequest request,
        CancellationToken cancellationToken)
    {
        var resultId = Guid.CreateVersion7();
        var appended = await db.QuerySingleOrDefaultAsync<ManualResultAppendRow>(
            ManualResultSql.Append,
            new
            {
                id = resultId,
                org_id = orgId,
                project_id = projectId,
                run_id = runId,
                run_case_id = request.RunCaseId,
                status = request.Status,
                note = request.Note,
                executed_by = memberId,
            },
            cancellationToken).ConfigureAwait(false);
        if (appended is null)
        {
            // The case is unknown, another run's, another project's or another tenant's.
            return Result.Failure<ManualResultDto>(ManualRunErrors.NotFound);
        }

        // Ids, the outcome and the sequence only: a note is customer text and never reaches the trail.
        audit.Describe(new AuditObject(
            "manual_run",
            runId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["run_id"] = runId.ToString("D"),
                ["run_case_id"] = request.RunCaseId.ToString("D"),
                ["result_id"] = resultId.ToString("D"),
                ["status"] = request.Status,
                ["seq"] = appended.Seq.ToString(CultureInfo.InvariantCulture),
            },
            ProjectId: projectId));

        var executedAt = new DateTimeOffset(DateTime.SpecifyKind(appended.ExecutedAt, DateTimeKind.Utc));
        return Result.Success(
            new ManualResultDto(resultId, request.RunCaseId, request.Status, request.Note, memberId, executedAt, appended.Seq),
            StatusCodes.Status201Created);
    }
}
