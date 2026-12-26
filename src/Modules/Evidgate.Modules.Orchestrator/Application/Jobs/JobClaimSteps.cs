using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Jobs;

/// <summary>What the agent claim and the hosted claim do the same way.</summary>
internal static class JobClaimSteps
{
    /// <summary>What a holder needs to send and finalize its shard; a null shard means no producer slot exists.</summary>
    internal static Task<ClaimFactsRow?> ReadFactsAsync(
        ITenantDb db, Guid orgId, Guid jobId, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<ClaimFactsRow>(
            JobLeaseSql.ClaimFacts,
            new { org_id = orgId, job_id = jobId },
            cancellationToken);

    /// <summary>Ends a queued job that cannot be scheduled; <paramref name="reason"/> is a closed word or nothing.</summary>
    internal static async ValueTask DiscardAsync(
        ITenantDb db,
        IAuditTrail audit,
        AuditActor actor,
        DiscardedJob job,
        string? reason,
        CancellationToken cancellationToken)
    {
        await db.ExecuteAsync(
            JobLeaseSql.Discard,
            new { org_id = job.OrgId, job_id = job.JobId },
            cancellationToken).ConfigureAwait(false);
        JobAudit.Record(
            audit,
            JobAudit.Unschedulable,
            actor,
            reason is null
                ? JobAudit.Subject(job.JobId, job.RunId, job.ProjectId, JobRules.Unschedulable)
                : JobAudit.Unfitted(job.JobId, job.RunId, job.ProjectId, reason));
    }
}

/// <summary>The job a claim sets aside.</summary>
internal readonly record struct DiscardedJob(Guid OrgId, Guid JobId, Guid RunId, Guid ProjectId);

/// <summary>The row of <see cref="JobLeaseSql.ClaimFacts"/>.</summary>
internal sealed record ClaimFactsRow(
    string ProducerId, int? Shard, string ManifestHash, string[] DisabledKinds, int AttemptOffset);
