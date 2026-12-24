using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Infrastructure.ManualRuns;
using Evidgate.Modules.Evidence.Contracts;

namespace Evidgate.Modules.Authoring.Application.ManualRuns;

/// <summary>
/// The open run case that owns a manual evidence upload. The run row is locked before its state is read, so a close
/// and an upload wait for each other: a close either wins (the upload is refused <c>manual_run_closed</c>) or waits
/// (the upload lands first and its file is named by the frozen revision).
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context, whose project must be the run's when set.</param>
internal sealed class ManualRunUploadSlots(
    ITenantDb db,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IManualRunUploadSlots
{
    /// <inheritdoc />
    public async ValueTask<Result<ManualRunUploadSlot>> LockOpenAsync(
        Guid orgId,
        Guid runId,
        Guid runCaseId,
        CancellationToken cancellationToken)
    {
        var locked = await db.QuerySingleOrDefaultAsync<ManualRunLockRow>(
            ManualRunLockSql.LockRun,
            new { run_id = runId, org_id = orgId },
            cancellationToken).ConfigureAwait(false);
        if (locked is null)
        {
            return Result.Failure<ManualRunUploadSlot>(ManualRunErrors.NotFound);
        }

        if (AuthoringRules.Project(locked.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ManualRunUploadSlot>(scopeError);
        }

        var caseId = await db.ScalarAsync<Guid?>(
            ManualRunLockSql.FindRunCase,
            new { org_id = orgId, project_id = locked.ProjectId, run_id = runId, run_case_id = runCaseId },
            cancellationToken).ConfigureAwait(false);
        if (caseId is null)
        {
            return Result.Failure<ManualRunUploadSlot>(ManualRunErrors.NotFound);
        }

        if (locked.State != ManualRunStates.Open)
        {
            return Result.Failure<ManualRunUploadSlot>(ManualRunErrors.Closed);
        }

        return Result.Success(new ManualRunUploadSlot(locked.ProjectId));
    }
}
