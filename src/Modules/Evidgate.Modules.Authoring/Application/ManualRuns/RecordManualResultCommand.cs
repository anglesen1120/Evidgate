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
using Evidgate.Modules.Authoring.Application.Import;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.ManualRuns;
using Evidgate.Modules.Evidence.Contracts;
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
/// <param name="files">Reads the files the append names, to refuse a foreign or incomplete one.</param>
[AuditedAction("authoring.manual_run.result.append")]
[Permission(Permissions.ManualRun.Write)]
internal sealed class RecordManualResultCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit,
    IManualEvidenceFiles files) : ICommandHandler<RecordManualResultCommand, Result<ManualResultDto>>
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

        // A failure here discards the result row with the transaction.
        var linked = new List<ManualEvidenceFile>(request.ArtifactIds.Count);
        if (request.ArtifactIds.Count > 0
            && !await LinkArtifactsAsync(orgId, runId, projectId, resultId, request, linked, cancellationToken).ConfigureAwait(false))
        {
            return Result.Failure<ManualResultDto>(ManualRunErrors.ArtifactUnavailable);
        }

        // Ids and the outcome only: a note is customer text and never reaches the trail.
        audit.Describe(new AuditObject(
            "manual_run",
            runId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["run_id"] = runId.ToString("D"),
                ["run_case_id"] = request.RunCaseId.ToString("D"),
                ["result_id"] = resultId.ToString("D"),
                ["status"] = request.Status,
            },
            ProjectId: projectId));

        var executedAt = new DateTimeOffset(DateTime.SpecifyKind(appended.ExecutedAt, DateTimeKind.Utc));
        return Result.Success(
            new ManualResultDto(
                resultId,
                request.RunCaseId,
                request.Status,
                request.Note,
                memberId,
                executedAt,
                appended.Seq,
                ManualResultFileMapper.Dtos(linked)),
            StatusCodes.Status201Created);
    }

    // Every refused, unknown, foreign, other-tenant, used or incomplete id answers the same 422, so no cause can
    // be probed; the insert only takes a ready file of this run case and reports how many rows it wrote.
    private async ValueTask<bool> LinkArtifactsAsync(
        Guid orgId,
        Guid runId,
        Guid projectId,
        Guid resultId,
        ManualResultRequest request,
        List<ManualEvidenceFile> linked,
        CancellationToken cancellationToken)
    {
        var found = await files.LockAsync(orgId, projectId, request.ArtifactIds, cancellationToken).ConfigureAwait(false);
        if (found.Count != request.ArtifactIds.Count
            || found.Any(f => f.RunCaseId != request.RunCaseId || f.State != ReadyState))
        {
            return false;
        }

        var linkIds = Enumerable.Range(0, request.ArtifactIds.Count).Select(_ => Guid.CreateVersion7()).ToArray();
        var inserted = await db.ExecuteAsync(
            ManualResultSql.InsertArtifacts,
            new
            {
                ids = linkIds,
                artifact_ids = found.Select(f => f.ArtifactId).ToArray(),
                digests = new ImportSql.TextArrayParameter(found.Select(f => f.Sha256).ToArray()),
                org_id = orgId,
                project_id = projectId,
                run_id = runId,
                run_case_id = request.RunCaseId,
                result_id = resultId,
            },
            cancellationToken).ConfigureAwait(false);
        if (inserted != request.ArtifactIds.Count)
        {
            return false;
        }

        linked.AddRange(found);
        return true;
    }

    private const string ReadyState = "ready";
}
