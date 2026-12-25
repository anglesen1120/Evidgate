using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Ingestion.Contracts;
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
/// Handler of <see cref="ClaimJobCommand"/>: frees the pool's expired leases, then leases the oldest queued job the
/// pool can still run, at most the pool's concurrency cap at once. A job that cannot be scheduled is set aside, so
/// it never blocks the pool.
/// </summary>
[AuditedAction(JobAudit.Claim)]
[Permission(Permissions.Job.Claim)]
internal sealed class ClaimJobCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IJobSpecReader specs,
    ICapabilityReader capabilities,
    IAuditTrail audit,
    IOptions<JobLeaseOptions> options)
    : ICommandHandler<ClaimJobCommand, Result<JobClaimDto>>
{
    // Both bound the work of one claim; the next claim takes the rest.
    internal const int ExpiredPerClaim = 10;
    internal const int DiscardedPerClaim = 10;

    /// <inheritdoc />
    public async ValueTask<Result<JobClaimDto>> Handle(ClaimJobCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(ClaimJobCommand));

        if (principals.Current is not { Kind: PrincipalKind.Agent, PoolId: { } poolId, CredentialId: { } credential }
            || !Guid.TryParse(credential, out var identityId))
        {
            return Result.Failure<JobClaimDto>(JobRules.NotAnAgent);
        }

        var claim = new Claimant(scopes.Require().OrgId, poolId, identityId, AuditActorResolver.From(principals.Current));
        var started = Stopwatch.GetTimestamp();
        var pool = await db.QuerySingleOrDefaultAsync<PoolRow>(
            JobLeaseSql.LockPool,
            new { org_id = claim.OrgId, pool_id = claim.PoolId },
            cancellationToken).ConfigureAwait(false);
        if (pool is null)
        {
            return Empty(started);
        }

        // The stored capability is read the way a pool body is, so a major this server dropped is refused here
        // (422) before the claim writes anything.
        var capability = ReadCapability(pool.Capability);
        if (!capability.IsSuccess)
        {
            return Result.Failure<JobClaimDto>(capability.Error!);
        }

        if (pool.State != AgentPoolRules.Active)
        {
            return Empty(started);
        }

        await FreeExpiredAsync(claim, cancellationToken).ConfigureAwait(false);
        var job = await TakeNextAsync(claim, pool, capability.Value, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            audit.Suppress();
        }

        EvidgateTelemetry.RecordJobClaim(job is not null, Stopwatch.GetElapsedTime(started));
        return Result.Success(new JobClaimDto(job));
    }

    private Result<JobClaimDto> Empty(long started)
    {
        audit.Suppress();
        EvidgateTelemetry.RecordJobClaim(false, Stopwatch.GetElapsedTime(started));
        return Result.Success(new JobClaimDto(null));
    }

    private Result<CapabilityDocument> ReadCapability(string stored)
    {
        using var document = JsonDocument.Parse(stored);
        // The capability is stored, not part of the request, so a refusal path starts at the member itself.
        return capabilities.Read(document.RootElement, string.Empty);
    }

    private Task<int> FreeExpiredAsync(Claimant claim, CancellationToken cancellationToken) =>
        JobLeaseExpiry.FreeAsync(
            db,
            audit,
            claim.Actor,
            new LeaseExpiryScope(
                claim.OrgId, claim.PoolId, null, ExpiredPerClaim, EvidgateTelemetry.JobLeaseSourceClaim),
            options.Value.MaxLeases,
            cancellationToken);

    private async ValueTask<ClaimedJobDto?> TakeNextAsync(
        Claimant claim,
        PoolRow pool,
        CapabilityDocument capability,
        CancellationToken cancellationToken)
    {
        if (await HeldCountAsync(claim, pool.Cap, cancellationToken).ConfigureAwait(false) >= pool.Cap)
        {
            return null;
        }

        var projects = await db.QueryAsync<Guid>(
            JobLeaseSql.PoolProjects,
            new { org_id = claim.OrgId, pool_id = claim.PoolId, max = ExecutionProfile.MaxProjects },
            cancellationToken).ConfigureAwait(false);
        var allowed = projects.ToHashSet();

        for (var tried = 0; tried < DiscardedPerClaim; tried++)
        {
            var next = await db.QuerySingleOrDefaultAsync<QueuedRow>(
                JobLeaseSql.NextQueued,
                new { org_id = claim.OrgId, pool_id = claim.PoolId },
                cancellationToken).ConfigureAwait(false);
            if (next is null)
            {
                return null;
            }

            if (Unmet(next, pool, capability, allowed) is { } reason)
            {
                await DiscardAsync(claim, next, reason, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var stored = await specs.ReadAsync(next.JobSpecHash, cancellationToken).ConfigureAwait(false);
            if (!stored.IsSuccess
                || stored.Value.RunId != next.RunId
                || stored.Value.Spec.SchemaVersion != JobRules.SpecSchemaVersion)
            {
                await DiscardAsync(claim, next, reason: null, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var leased = await LeaseAsync(claim, next, stored.Value.Spec, cancellationToken).ConfigureAwait(false);
            if (leased is not null)
            {
                return leased;
            }

            await DiscardAsync(claim, next, JobRules.SlotMissing, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    // The pool capability and membership were read under the pool's lock; a candidate is re-checked because a pool
    // can be changed between the insert of a job and this claim.
    private static string? Unmet(QueuedRow job, PoolRow pool, CapabilityDocument capability, HashSet<Guid> projects)
    {
        var requirement = JobSpecCodec.Read<JobRequirement>(Encoding.UTF8.GetBytes(job.CapabilityRequirement));
        if (requirement is null)
        {
            return JobRules.RequirementUnreadable;
        }

        if (CapabilityMatcher.FirstUnmet(requirement, pool.State, capability) is { } clause)
        {
            return JobRules.ClauseName(clause);
        }

        if (!pool.HasProfile)
        {
            return JobRules.ProfileRemoved;
        }

        return projects.Contains(job.ProjectId) ? null : JobRules.ProjectRemoved;
    }

    private Task<int> HeldCountAsync(Claimant claim, int cap, CancellationToken cancellationToken) =>
        db.ScalarAsync<int>(
            JobLeaseSql.HeldCount,
            new { org_id = claim.OrgId, pool_id = claim.PoolId, cap },
            cancellationToken);

    private async ValueTask<ClaimedJobDto?> LeaseAsync(
        Claimant claim,
        QueuedRow job,
        JobSpec spec,
        CancellationToken cancellationToken)
    {
        var facts = await db.QuerySingleOrDefaultAsync<FactsRow>(
            JobLeaseSql.ClaimFacts,
            new { org_id = claim.OrgId, job_id = job.JobId },
            cancellationToken).ConfigureAwait(false);
        if (facts?.Shard is not { } shard)
        {
            return null;
        }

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
            JobSpecCodec.Text(JobSpecCodec.Canonicalize(spec)),
            facts.ProducerId,
            shard,
            facts.ManifestHash,
            [.. facts.DisabledKinds.Order(StringComparer.Ordinal)],
            facts.AttemptOffset);
    }

    private async ValueTask DiscardAsync(
        Claimant claim,
        QueuedRow job,
        string? reason,
        CancellationToken cancellationToken)
    {
        await db.ExecuteAsync(
            JobLeaseSql.Discard,
            new { org_id = claim.OrgId, job_id = job.JobId },
            cancellationToken).ConfigureAwait(false);
        JobAudit.Record(
            audit,
            JobAudit.Unschedulable,
            claim.Actor,
            reason is null
                ? JobAudit.Subject(job.JobId, job.RunId, job.ProjectId, JobRules.Unschedulable)
                : JobAudit.Unfitted(job.JobId, job.RunId, job.ProjectId, reason));
    }

    private sealed record Claimant(Guid OrgId, Guid PoolId, Guid IdentityId, AuditActor Actor);

    private sealed record PoolRow(string State, string Capability, bool HasProfile, int Cap);

    private sealed record QueuedRow(
        Guid JobId, Guid RunId, Guid ProjectId, string JobSpecHash, string CapabilityRequirement);

    private sealed record FactsRow(
        string ProducerId, int? Shard, string ManifestHash, string[] DisabledKinds, int AttemptOffset);

    private sealed record LeasedRow(int Epoch, DateTimeOffset ExpiresAt);
}
