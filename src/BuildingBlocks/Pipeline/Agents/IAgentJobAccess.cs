using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.BuildingBlocks.Pipeline.Agents;

/// <summary>A job of one run, as one holder holds or held it. An agent or hosted worker writes to a run only through one.</summary>
/// <param name="JobId">The job.</param>
/// <param name="ProjectId">The run's project: an agent token names none, so it is never taken from the caller.</param>
/// <param name="ShardId">The job's shard, which is also the producer id its holder writes under.</param>
/// <param name="HeldEpochs">Every epoch this holder has held a lease of the job at.</param>
/// <param name="LiveEpoch">The epoch of its active, unexpired lease by the database clock; null when it holds none.</param>
public sealed record AgentJob(
    Guid JobId,
    Guid ProjectId,
    string ShardId,
    IReadOnlyList<int> HeldEpochs,
    int? LiveEpoch)
{
    /// <summary>
    /// The producer slot owner of the job. The slot belongs to the job rather than to the identity, so a second
    /// holder of the same job can write and no holder of another job can.
    /// </summary>
    public string ProducerOwnerId => ProducerOwnerOf(JobId);

    /// <summary>The owner a job's slot is bound to; a hosted run binds it when the job is queued.</summary>
    public static string ProducerOwnerOf(Guid jobId) => $"job:{jobId:D}";
}

/// <summary>What a hosted job token is bound to, inside the organization the request runs as.</summary>
/// <param name="ProjectId">The run's project.</param>
/// <param name="RunId">The run.</param>
/// <param name="JobId">The job.</param>
/// <param name="Epoch">The lease epoch the claim answered; a later claim makes the token stale.</param>
/// <param name="ScriptId">The generated script the run is pinned to.</param>
/// <param name="ContentHash">The <c>sha256:</c> hash of the pinned revision.</param>
public sealed record HostedJobBinding(
    Guid ProjectId,
    Guid RunId,
    Guid JobId,
    int Epoch,
    Guid ScriptId,
    string ContentHash);

/// <summary>
/// Who holds job leases: a tenant's agent identity, or the platform's hosted worker acting on one job.
/// </summary>
/// <param name="CredentialId">The service identity of an agent, or the hosted worker's id.</param>
/// <param name="Hosted">The job a hosted worker's token is bound to; null for an agent.</param>
public sealed record JobHolder(Guid CredentialId, HostedJobBinding? Hosted)
{
    /// <summary>The holder a caller writes as; null for a caller that leases no jobs.</summary>
    public static JobHolder? From(IRequestPrincipal? principal) => principal switch
    {
        { Kind: PrincipalKind.Agent } when Guid.TryParse(principal.CredentialId, out var identity) =>
            new JobHolder(identity, Hosted: null),
        { Kind: PrincipalKind.HostedJob, HostedJob: { } binding }
            when Guid.TryParse(principal.CredentialId, out var worker) => new JobHolder(worker, binding),
        _ => null,
    };
}

/// <summary>Signs the token a hosted worker uses for everything after its claim.</summary>
public interface IHostedJobTokenIssuer
{
    /// <summary>A token bound to the organization, worker and job, valid until <paramref name="expiresAt"/>.</summary>
    string Issue(Guid orgId, Guid workerId, HostedJobBinding binding, DateTimeOffset expiresAt);
}

/// <summary>
/// The one reader of job leases for the routes a lease holder writes through. Every method answers null for a run or
/// job the holder never leased, whatever else is true of it; for a hosted worker also for any job other than the one
/// its token is bound to.
/// </summary>
/// <remarks>
/// Lock order, which claim, run cancel and every writer keep: the run row first, then the job row, then its lease,
/// then the producer slot. A claim locks a job and shares its run without waiting, so it never closes a cycle.
/// </remarks>
public interface IAgentJobAccess
{
    /// <summary>The job by id, unlocked.</summary>
    ValueTask<AgentJob?> FindByIdAsync(JobHolder holder, Guid runId, Guid jobId, CancellationToken cancellationToken);

    /// <summary>The job of the run's shard the holder leases now, else the latest one it held, unlocked.</summary>
    ValueTask<AgentJob?> FindByShardAsync(JobHolder holder, Guid runId, string shardId, CancellationToken cancellationToken);

    /// <summary>
    /// Shares the job row until the transaction ends, then reads the lease again: no claim and no expiry can
    /// supersede <see cref="AgentJob.LiveEpoch"/> before the caller commits. Take any lock on the run row first.
    /// </summary>
    ValueTask<AgentJob?> LockAsync(JobHolder holder, Guid runId, Guid jobId, CancellationToken cancellationToken);

    /// <summary>Whether none of the execution keys is planned in a shard other than <paramref name="shardId"/>.</summary>
    ValueTask<bool> AllInShardAsync(
        Guid runId,
        string shardId,
        IReadOnlyCollection<string> executionKeys,
        CancellationToken cancellationToken);
}

/// <summary>The refusals an agent meets on every route it writes through.</summary>
public static class AgentJobErrors
{
    /// <summary>One answer for an unknown job and for a job of another run, pool, organization or identity.</summary>
    public static Error NotFound { get; } = Error.NotFound("the job does not exist");

    /// <summary>The identity held the job and no longer does.</summary>
    public static Error StaleLease { get; } =
        Error.Conflict(ApiErrorCode.StaleLease, "the lease is no longer yours; stop the job");
}
