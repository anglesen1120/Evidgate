using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Jobs;

/// <summary>Which leases one expiry pass frees: an org's whole pool, or one job the sweep already named.</summary>
internal sealed record LeaseExpiryScope(
    Guid OrgId, Guid? PoolId, Guid? JobId, int Batch, string Source);

/// <summary>
/// The one rule that frees a lease past its end, shared by the claim's lazy path and the expired-lease sweep: the
/// lease becomes expired and the job lost when it is side-effecting or has spent its lease budget, queued otherwise.
/// The epoch only rises at a claim. The job row is locked before its lease; the lock holder's commit is re-read.
/// </summary>
internal static class JobLeaseExpiry
{
    /// <summary>Frees up to <c>Batch</c> expired leases, records each audit row and the metric, returns the count.</summary>
    internal static async Task<int> FreeAsync(
        ITenantDb db,
        IAuditTrail audit,
        AuditActor actor,
        LeaseExpiryScope scope,
        int maxLeases,
        CancellationToken cancellationToken)
    {
        var freed = await db.QueryAsync<FreedLease>(
            scope.JobId is null ? JobLeaseSql.ExpireLeases : JobLeaseSql.ExpireNamedLease,
            new
            {
                org_id = scope.OrgId,
                pool_id = scope.PoolId,
                job_id = scope.JobId,
                batch = scope.Batch,
                max_leases = maxLeases,
            },
            cancellationToken).ConfigureAwait(false);

        foreach (var job in freed)
        {
            var lost = job.State == JobRules.Lost;
            JobAudit.Record(
                audit,
                lost ? JobAudit.Lose : JobAudit.LeaseExpire,
                actor,
                JobAudit.Expired(
                    job.JobId, job.RunId, job.ProjectId, job.State, job.Epoch, job.HolderId, scope.Source));
            EvidgateTelemetry.RecordJobLeaseExpired(lost, scope.Source);
        }

        return freed.Count;
    }

    internal sealed record FreedLease(
        Guid JobId, Guid RunId, Guid ProjectId, string State, int Epoch, Guid HolderId);
}
