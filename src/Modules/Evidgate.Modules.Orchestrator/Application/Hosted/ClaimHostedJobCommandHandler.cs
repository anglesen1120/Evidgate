using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Application.Jobs;
using Evidgate.Modules.Orchestrator.Application.JobSpecs;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Orchestrator.Application.Hosted;

/// <summary>Leases one candidate job to the hosted worker, or answers the lease it already holds under the key.</summary>
/// <param name="JobId">The candidate, of the organization the caller published as the tenant.</param>
/// <param name="ClaimKey">The request's <c>Idempotency-Key</c>.</param>
[Permission(Permissions.Job.Claim)]
internal sealed record ClaimHostedJobCommand(Guid JobId, string ClaimKey) : ICommand<Result<HostedJobClaimDto>>;

/// <summary>
/// Handler of <see cref="ClaimHostedJobCommand"/>. The answer holds a token, so it is never stored for replay: the
/// lease keeps the claim key, and the same key is answered from the live lease with a new token. A queued job that
/// may no longer run ends <c>unschedulable</c>, as in an agent's claim.
/// </summary>
[AuditedAction(JobAudit.Claim)]
[Permission(Permissions.Job.Claim)]
internal sealed class ClaimHostedJobCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    JobSpecReader specs,
    IRunScriptPins pins,
    IHostedJobTokenIssuer tokens,
    IAuditTrail audit,
    IOptions<JobLeaseOptions> options,
    IOptions<HostedRunOptions> hosted)
    : ICommandHandler<ClaimHostedJobCommand, Result<HostedJobClaimDto>>
{
    /// <summary>How long a job token outlives the job's execution limit: the time to upload and finalize.</summary>
    internal static readonly TimeSpan TokenMargin = TimeSpan.FromMinutes(5);

    /// <inheritdoc />
    public async ValueTask<Result<HostedJobClaimDto>> Handle(
        ClaimHostedJobCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(ClaimHostedJobCommand));

        if (principals.Current is not { Kind: PrincipalKind.HostedWorker, CredentialId: { } credential }
            || !Guid.TryParse(credential, out var workerId))
        {
            return Result.Failure<HostedJobClaimDto>(JobRules.NotAHostedWorker);
        }

        // Before any row lock, and before a held lease is answered again: a stopped platform answers no claim.
        if (!await HostedExecution.IsOpenAsync(db, cancellationToken).ConfigureAwait(false))
        {
            audit.Suppress();
            return Result.Success(new HostedJobClaimDto(null));
        }

        var claim = new Claimant(
            scopes.Require().OrgId, workerId, command.JobId, command.ClaimKey,
            AuditActorResolver.From(principals.Current));

        // Before the replay read, so a retry that overlaps the first request under its key sees that lease.
        await db.ExecuteAsync(HostedJobSql.LockSlots, new { org_id = claim.OrgId }, cancellationToken)
            .ConfigureAwait(false);
        if (await ReplayAsync(claim, cancellationToken).ConfigureAwait(false) is { } held)
        {
            audit.Suppress();
            return Result.Success(new HostedJobClaimDto(held));
        }

        var job = await TakeAsync(claim, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            audit.Suppress();
        }

        return Result.Success(new HostedJobClaimDto(job));
    }

    private async ValueTask<HostedClaimedJobDto?> ReplayAsync(Claimant claim, CancellationToken cancellationToken)
    {
        var held = await db.QuerySingleOrDefaultAsync<HeldRow>(
            HostedJobSql.HeldByKey,
            new { org_id = claim.OrgId, job_id = claim.JobId, worker_id = claim.WorkerId, claim_key = claim.Key },
            cancellationToken).ConfigureAwait(false);
        if (held is null)
        {
            return null;
        }

        var stored = await specs.ReadHostedAsync(held.JobSpecHash, cancellationToken).ConfigureAwait(false);
        var request = await ReadRequestAsync(claim.OrgId, held.RunId, cancellationToken).ConfigureAwait(false);
        var facts = await JobClaimSteps.ReadFactsAsync(db, claim.OrgId, claim.JobId, cancellationToken)
            .ConfigureAwait(false);
        if (!stored.IsSuccess || request is null || facts?.Shard is not { } shard)
        {
            return null;
        }

        var leased = new Leased(
            held.LeaseId, held.Epoch, held.ExpiresAt, held.ExecutionTimeoutAt, held.RunId, held.ProjectId,
            held.JobSpecHash);
        return Describe(claim, leased, new Admitted(stored.Value, request, facts, shard));
    }

    private async ValueTask<HostedClaimedJobDto?> TakeAsync(Claimant claim, CancellationToken cancellationToken)
    {
        // The candidate list only advises: the organization's limit is decided here, under its lock.
        if (await AtSlotLimitAsync(claim.OrgId, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var queued = await db.QuerySingleOrDefaultAsync<QueuedRow>(
            HostedJobSql.LockQueued,
            new { org_id = claim.OrgId, job_id = claim.JobId },
            cancellationToken).ConfigureAwait(false);
        if (queued is null)
        {
            return null;
        }

        var (admitted, reason) = await AdmitAsync(claim, queued, cancellationToken).ConfigureAwait(false);
        if (admitted is null)
        {
            var discarded = new DiscardedJob(claim.OrgId, claim.JobId, queued.RunId, queued.ProjectId);
            await JobClaimSteps.DiscardAsync(db, audit, claim.Actor, discarded, reason, cancellationToken)
                .ConfigureAwait(false);
            return null;
        }

        return await LeaseAsync(claim, queued, admitted, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<bool> AtSlotLimitAsync(Guid orgId, CancellationToken cancellationToken)
    {
        var held = await db.QuerySingleOrDefaultAsync<int>(
            HostedJobSql.HeldSlots, new { org_id = orgId }, cancellationToken).ConfigureAwait(false);
        return held >= hosted.Value.ConcurrentJobsPerOrganization;
    }

    // Every other reason not to start a queued hosted job is decided here; each one ends the job.
    private async ValueTask<(Admitted? Admitted, string? Reason)> AdmitAsync(
        Claimant claim,
        QueuedRow job,
        CancellationToken cancellationToken)
    {
        var stored = await specs.ReadHostedAsync(job.JobSpecHash, cancellationToken).ConfigureAwait(false);
        if (!stored.IsSuccess || stored.Value.RunId != job.RunId)
        {
            return (null, null);
        }

        var spec = stored.Value.Spec;
        var request = await ReadRequestAsync(claim.OrgId, job.RunId, cancellationToken).ConfigureAwait(false);
        if (request is null
            || request.ScriptRevisionId != spec.Source.ScriptRevisionId
            || !string.Equals(request.ContentHash, spec.Source.Sha256, StringComparison.Ordinal))
        {
            return (null, null);
        }

        var facts = await JobClaimSteps.ReadFactsAsync(db, claim.OrgId, claim.JobId, cancellationToken)
            .ConfigureAwait(false);
        if (facts?.Shard is not { } shard)
        {
            return (null, JobRules.SlotMissing);
        }

        if (!await OriginsLiveAsync(claim.OrgId, job.ProjectId, spec, cancellationToken).ConfigureAwait(false))
        {
            return (null, JobRules.OriginRemoved);
        }

        var script = await pins.LockRevisionAsync(job.ProjectId, request.ScriptRevisionId, cancellationToken)
            .ConfigureAwait(false);
        return script is { Retired: false }
            && script.ScriptId == request.ScriptId
            && string.Equals(script.ContentHash, request.ContentHash, StringComparison.Ordinal)
                ? (new Admitted(stored.Value, request, facts, shard), null)
                : (null, JobRules.ScriptRetired);
    }

    // The document is handed out unchanged, so every site it names has to be declared still.
    private async ValueTask<bool> OriginsLiveAsync(
        Guid orgId,
        Guid projectId,
        HostedJobSpec spec,
        CancellationToken cancellationToken)
    {
        var rows = await db.QueryAsync<LiveOriginRow>(
            HostedOriginSql.ListLive,
            new { org_id = orgId, project_id = projectId },
            cancellationToken).ConfigureAwait(false);
        var live = rows.Select(row => row.Render()).ToHashSet(StringComparer.Ordinal);

        return live.Contains(spec.StartOrigin) && spec.AllowedOrigins.All(live.Contains);
    }

    private Task<RequestRow?> ReadRequestAsync(Guid orgId, Guid runId, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<RequestRow>(
            HostedJobSql.Request,
            new { org_id = orgId, run_id = runId },
            cancellationToken);

    private async ValueTask<HostedClaimedJobDto> LeaseAsync(
        Claimant claim,
        QueuedRow job,
        Admitted admitted,
        CancellationToken cancellationToken)
    {
        var leaseId = Guid.CreateVersion7();
        var lease = await db.QuerySingleOrDefaultAsync<LeaseRow>(
            JobLeaseSql.HostedLease,
            new
            {
                org_id = claim.OrgId,
                job_id = claim.JobId,
                lease_id = leaseId,
                worker_id = claim.WorkerId,
                claim_key = claim.Key,
                lease_seconds = options.Value.LeaseSeconds,
                execution_seconds = admitted.Document.Spec.ExecutionTimeoutS,
            },
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"job {claim.JobId} left the queue while this claim held its lock");

        audit.Describe(JobAudit.Subject(claim.JobId, job.RunId, job.ProjectId, JobRules.Leased, lease.Epoch));
        var leased = new Leased(
            leaseId, lease.Epoch, lease.ExpiresAt, lease.ExecutionTimeoutAt, job.RunId, job.ProjectId, job.JobSpecHash);
        return Describe(claim, leased, admitted);
    }

    private HostedClaimedJobDto Describe(Claimant claim, Leased lease, Admitted admitted)
    {
        var binding = new HostedJobBinding(
            lease.ProjectId, lease.RunId, claim.JobId, lease.Epoch,
            admitted.Request.ScriptId, admitted.Request.ContentHash);
        var tokenExpiresAt = lease.ExecutionTimeoutAt + TokenMargin;

        return new HostedClaimedJobDto(
            claim.JobId,
            lease.LeaseId,
            lease.Epoch,
            lease.ExpiresAt,
            options.Value.HeartbeatIntervalSeconds,
            JobSpecCodec.Text(admitted.Document.Utf8),
            admitted.Facts.ProducerId,
            admitted.Shard,
            admitted.Facts.ManifestHash,
            [.. admitted.Facts.DisabledKinds.Order(StringComparer.Ordinal)],
            admitted.Facts.AttemptOffset,
            lease.JobSpecHash,
            lease.ProjectId,
            admitted.Request.ScriptId,
            tokens.Issue(claim.OrgId, claim.WorkerId, binding, tokenExpiresAt),
            tokenExpiresAt);
    }

    private sealed record Claimant(Guid OrgId, Guid WorkerId, Guid JobId, string Key, AuditActor Actor);

    private sealed record Admitted(StoredHostedJobSpec Document, RequestRow Request, ClaimFactsRow Facts, int Shard);

    private sealed record Leased(
        Guid LeaseId,
        int Epoch,
        DateTimeOffset ExpiresAt,
        DateTimeOffset ExecutionTimeoutAt,
        Guid RunId,
        Guid ProjectId,
        string JobSpecHash);

    private sealed record QueuedRow(Guid RunId, Guid ProjectId, string JobSpecHash);

    private sealed record HeldRow(
        Guid LeaseId,
        int Epoch,
        DateTimeOffset ExpiresAt,
        DateTimeOffset ExecutionTimeoutAt,
        Guid RunId,
        Guid ProjectId,
        string JobSpecHash);

    private sealed record RequestRow(Guid ScriptRevisionId, Guid ScriptId, string ContentHash);

    private sealed record LeaseRow(int Epoch, DateTimeOffset ExpiresAt, DateTimeOffset ExecutionTimeoutAt);
}
