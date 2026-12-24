using System.Diagnostics;
using System.Text;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Orchestrator.Application.Jobs;

/// <summary>Claims the oldest job of the calling agent's pool.</summary>
/// <param name="IdentityId">The calling agent's service identity, from its token.</param>
/// <param name="IdempotencyKey">The request's <c>Idempotency-Key</c>.</param>
[Permission(Permissions.Job.Claim)]
internal sealed record ClaimJobCommand(string IdentityId, string IdempotencyKey)
    : ICommand<Result<JobClaimDto>>, IIdempotentCommand
{
    // Per identity: one agent's key must never replay the job another agent was given.
    string IIdempotentCommand.Operation => $"job:claim:{IdentityId}";
}

/// <summary>
/// Handler of <see cref="ClaimJobCommand"/>: frees the pool's expired leases, then leases the oldest queued job whose
/// document can be read. A job whose document cannot be read is set aside, so it never blocks the pool.
/// </summary>
[AuditedAction(JobAudit.Claim)]
[Permission(Permissions.Job.Claim)]
internal sealed class ClaimJobCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IJobSpecReader specs,
    IAuditTrail audit,
    IOptions<JobLeaseOptions> options)
    : ICommandHandler<ClaimJobCommand, Result<JobClaimDto>>
{
    // Both bound the work of one claim; the next claim takes the rest.
    internal const int ExpiredPerClaim = 10;
    internal const int UnreadablePerClaim = 10;

    /// <inheritdoc />
    public async ValueTask<Result<JobClaimDto>> Handle(ClaimJobCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(ClaimJobCommand));

        if (principals.Current is not { Kind: PrincipalKind.Agent, PoolId: { } poolId, CredentialId: { } credential }
            || !Guid.TryParse(credential, out var identityId))
        {
            return Result.Failure<JobClaimDto>(JobRules.NotAnAgent);
        }

        var started = Stopwatch.GetTimestamp();
        var claim = new Claimant(scopes.Require().OrgId, poolId, identityId, AuditActorResolver.From(principals.Current));
        await FreeExpiredAsync(claim, cancellationToken).ConfigureAwait(false);
        var job = await TakeNextAsync(claim, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            audit.Suppress();
        }

        EvidgateTelemetry.RecordJobClaim(job is not null, Stopwatch.GetElapsedTime(started));
        return Result.Success(new JobClaimDto(job));
    }

    private async ValueTask FreeExpiredAsync(Claimant claim, CancellationToken cancellationToken)
    {
        var freed = await db.QueryAsync<FreedRow>(
            JobLeaseSql.ExpireLeases,
            new
            {
                org_id = claim.OrgId,
                pool_id = claim.PoolId,
                batch = ExpiredPerClaim,
                max_leases = options.Value.MaxLeases,
            },
            cancellationToken).ConfigureAwait(false);

        foreach (var job in freed)
        {
            var lost = job.State == JobRules.Lost;
            JobAudit.Record(
                audit,
                lost ? JobAudit.Lose : JobAudit.LeaseExpire,
                claim.Actor,
                JobAudit.Expired(job.JobId, job.RunId, job.ProjectId, job.State, job.Epoch, job.HolderId));
            EvidgateTelemetry.RecordJobLeaseExpired(lost);
        }
    }

    private async ValueTask<ClaimedJobDto?> TakeNextAsync(Claimant claim, CancellationToken cancellationToken)
    {
        for (var unreadable = 0; unreadable < UnreadablePerClaim; unreadable++)
        {
            var next = await db.QuerySingleOrDefaultAsync<QueuedRow>(
                JobLeaseSql.NextQueued,
                new { org_id = claim.OrgId, pool_id = claim.PoolId },
                cancellationToken).ConfigureAwait(false);
            if (next is null)
            {
                return null;
            }

            var stored = await specs.ReadAsync(next.JobSpecHash, cancellationToken).ConfigureAwait(false);
            if (stored.IsSuccess
                && stored.Value.RunId == next.RunId
                && stored.Value.Spec.SchemaVersion == JobRules.SpecSchemaVersion)
            {
                return await LeaseAsync(claim, next, stored.Value.Spec, cancellationToken).ConfigureAwait(false);
            }

            await DiscardAsync(claim, next, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private async ValueTask<ClaimedJobDto> LeaseAsync(
        Claimant claim,
        QueuedRow job,
        JobSpec spec,
        CancellationToken cancellationToken)
    {
        var leaseId = Guid.CreateVersion7();
        var lease = await db.QuerySingleOrDefaultAsync<LeasedRow>(
            JobLeaseSql.Lease,
            new
            {
                org_id = claim.OrgId,
                job_id = job.JobId,
                lease_id = leaseId,
                identity_id = claim.IdentityId,
                lease_seconds = options.Value.LeaseSeconds,
                execution_seconds = spec.ExecutionTimeoutS,
            },
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"job {job.JobId} left the queue while this claim held its lock");

        audit.Describe(JobAudit.Subject(job.JobId, job.RunId, job.ProjectId, JobRules.Leased, lease.Epoch));
        return new ClaimedJobDto(
            job.JobId,
            leaseId,
            lease.Epoch,
            lease.ExpiresAt,
            options.Value.HeartbeatIntervalSeconds,
            JobSpecCodec.Text(JobSpecCodec.Canonicalize(spec)));
    }

    private async ValueTask DiscardAsync(Claimant claim, QueuedRow job, CancellationToken cancellationToken)
    {
        await db.ExecuteAsync(
            JobLeaseSql.Discard,
            new { org_id = claim.OrgId, job_id = job.JobId },
            cancellationToken).ConfigureAwait(false);
        JobAudit.Record(
            audit,
            JobAudit.Unschedulable,
            claim.Actor,
            JobAudit.Subject(job.JobId, job.RunId, job.ProjectId, JobRules.Unschedulable));
    }

    private sealed record Claimant(Guid OrgId, Guid PoolId, Guid IdentityId, AuditActor Actor);

    private sealed record FreedRow(Guid JobId, Guid RunId, Guid ProjectId, string State, int Epoch, Guid HolderId);

    private sealed record QueuedRow(Guid JobId, Guid RunId, Guid ProjectId, string JobSpecHash);

    private sealed record LeasedRow(int Epoch, DateTimeOffset ExpiresAt);
}
