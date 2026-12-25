using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Orchestrator.Application.Jobs;

/// <summary>Extends the calling agent's lease on a job and may report that the job runs or finished.</summary>
/// <param name="JobId">The job.</param>
/// <param name="Body">The request body.</param>
[Permission(Permissions.Job.Execute)]
internal sealed record HeartbeatJobCommand(Guid JobId, ReadOnlyMemory<byte> Body) : ICommand<Result<JobHeartbeatDto>>;

/// <summary>
/// Handler of <see cref="HeartbeatJobCommand"/>. Only the holder of the live lease at the job's epoch changes anything:
/// an ended lease is refused even when nobody has claimed the job since. A finished report says only that the agent
/// stopped; it decides nothing about the run.
/// </summary>
[AuditedAction(JobAudit.Finish)]
[Permission(Permissions.Job.Execute)]
internal sealed class HeartbeatJobCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IAuditTrail audit,
    IOptions<JobLeaseOptions> options)
    : ICommandHandler<HeartbeatJobCommand, Result<JobHeartbeatDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<JobHeartbeatDto>> Handle(HeartbeatJobCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(HeartbeatJobCommand));

        if (principals.Current is not { Kind: PrincipalKind.Agent, PoolId: { } poolId, CredentialId: { } credential }
            || !Guid.TryParse(credential, out var identityId))
        {
            return Result.Failure<JobHeartbeatDto>(JobRules.NotAnAgent);
        }

        var (beat, invalid) = JobHeartbeatBody.Read(command.Body);
        if (beat is null)
        {
            return Result.Failure<JobHeartbeatDto>(invalid!);
        }

        var orgId = scopes.Require().OrgId;
        var job = await db.QuerySingleOrDefaultAsync<JobRow>(
            JobLeaseSql.LockJob,
            new { org_id = orgId, pool_id = poolId, job_id = command.JobId },
            cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return Result.Failure<JobHeartbeatDto>(AgentJobErrors.NotFound);
        }

        var lease = await db.QuerySingleOrDefaultAsync<LeaseRow>(
            JobLeaseSql.HeldLease,
            new { org_id = orgId, job_id = command.JobId, lease_id = beat.LeaseId },
            cancellationToken).ConfigureAwait(false);
        var held = lease is not null
            && lease.IdentityId == identityId
            && lease.Epoch == beat.Epoch
            && job.Epoch == beat.Epoch;

        // A finished report whose answer was lost is sent again; it changes nothing.
        if (held && beat.Status == JobRules.Finished && job.State == JobRules.Finished
            && lease!.Outcome == JobRules.LeaseCompleted)
        {
            audit.Suppress();
            return Accepted(command.JobId, beat, JobRules.Finished, lease.ExpiresAt, job.FinishReason);
        }

        if (job.State is JobRules.Finished or JobRules.Canceled)
        {
            return Result.Failure<JobHeartbeatDto>(JobRules.JobFinished);
        }

        if (!held || lease!.Outcome != JobRules.LeaseActive || !lease.Live)
        {
            return Result.Failure<JobHeartbeatDto>(AgentJobErrors.StaleLease);
        }

        var call = new Call(orgId, command.JobId, beat);
        return beat.Status == JobRules.Finished
            ? await FinishAsync(call, job, lease.ExpiresAt, cancellationToken).ConfigureAwait(false)
            : await ExtendAsync(call, job, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<Result<JobHeartbeatDto>> ExtendAsync(Call call, JobRow job, CancellationToken cancellationToken)
    {
        var state = job.State;
        if (call.Beat.Status == JobRules.Running && state == JobRules.Leased)
        {
            state = JobRules.Running;
            await db.ExecuteAsync(
                JobLeaseSql.SetState,
                new { org_id = call.OrgId, job_id = call.JobId, state },
                cancellationToken).ConfigureAwait(false);
        }

        var extended = await db.QuerySingleOrDefaultAsync<ExtendedRow>(
            JobLeaseSql.Extend,
            new { org_id = call.OrgId, lease_id = call.Beat.LeaseId, lease_seconds = options.Value.LeaseSeconds },
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"the lease of job {call.JobId} ended while the job was locked");

        audit.Suppress();
        return Accepted(call.JobId, call.Beat, state, extended.ExpiresAt, job.FinishReason);
    }

    private async ValueTask<Result<JobHeartbeatDto>> FinishAsync(
        Call call,
        JobRow job,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        await db.ExecuteAsync(
            JobLeaseSql.Complete,
            new { org_id = call.OrgId, lease_id = call.Beat.LeaseId },
            cancellationToken).ConfigureAwait(false);
        // The reason is written with the state: the database refuses one on a job that is not finished.
        await db.ExecuteAsync(
            JobLeaseSql.Finish,
            new { org_id = call.OrgId, job_id = call.JobId, reason = call.Beat.Reason },
            cancellationToken).ConfigureAwait(false);

        audit.Describe(JobAudit.Subject(
            call.JobId, job.RunId, job.ProjectId, JobRules.Finished, call.Beat.Epoch, call.Beat.Reason));
        return Accepted(call.JobId, call.Beat, JobRules.Finished, expiresAt, call.Beat.Reason);
    }

    private static Result<JobHeartbeatDto> Accepted(
        Guid jobId, JobHeartbeat beat, string state, DateTimeOffset expiresAt, string? reason) =>
        Result.Success(new JobHeartbeatDto(jobId, beat.LeaseId, beat.Epoch, state, expiresAt, reason));

    private sealed record Call(Guid OrgId, Guid JobId, JobHeartbeat Beat);

    private sealed record JobRow(Guid RunId, Guid ProjectId, string State, int Epoch, string? FinishReason);

    private sealed record LeaseRow(Guid IdentityId, int Epoch, string Outcome, DateTimeOffset ExpiresAt, bool Live);

    private sealed record ExtendedRow(DateTimeOffset ExpiresAt);
}
