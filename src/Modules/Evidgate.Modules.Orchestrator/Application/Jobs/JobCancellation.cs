using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Jobs;

/// <summary>Cancels the open jobs of a run and releases their leases, in the transaction that cancels the run.</summary>
internal static class JobCancellation
{
    internal static async Task<int> CancelOpenAsync(
        ITenantDb db,
        IAuditTrail audit,
        AuditActor actor,
        (Guid OrgId, Guid ProjectId, Guid RunId) run,
        CancellationToken cancellationToken)
    {
        var canceled = await db.QueryAsync<Guid>(
            JobLeaseSql.CancelOpen,
            new { org_id = run.OrgId, run_id = run.RunId },
            cancellationToken).ConfigureAwait(false);

        foreach (var jobId in canceled)
        {
            JobAudit.Record(
                audit,
                JobAudit.Cancel,
                actor,
                JobAudit.Subject(jobId, run.RunId, run.ProjectId, JobRules.Canceled));
        }

        return canceled.Count;
    }
}
