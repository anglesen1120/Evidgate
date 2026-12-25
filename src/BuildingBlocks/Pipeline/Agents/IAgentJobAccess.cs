using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.BuildingBlocks.Pipeline.Agents;

/// <summary>A job of one run, as one agent identity holds or held it. An agent writes to a run only through one.</summary>
/// <param name="JobId">The job.</param>
/// <param name="ProjectId">The run's project: an agent token names none, so it is never taken from the caller.</param>
/// <param name="ShardId">The job's shard, which is also the producer id its holder writes under.</param>
/// <param name="HeldEpochs">Every epoch this identity has held a lease of the job at.</param>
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
    public string ProducerOwnerId => $"job:{JobId:D}";
}

/// <summary>
/// The one reader of job leases for the routes an agent writes through. Every method answers null for a run or job
/// the identity never leased, whatever else is true of it.
/// </summary>
/// <remarks>
/// Lock order, which claim, run cancel and every writer keep: the run row first, then the job row, then its lease,
/// then the producer slot. A claim locks a job and shares its run without waiting, so it never closes a cycle.
/// </remarks>
public interface IAgentJobAccess
{
    /// <summary>The job by id, unlocked.</summary>
    ValueTask<AgentJob?> FindByIdAsync(Guid identityId, Guid runId, Guid jobId, CancellationToken cancellationToken);

    /// <summary>The job of the run's shard the identity leases now, else the latest one it held, unlocked.</summary>
    ValueTask<AgentJob?> FindByShardAsync(Guid identityId, Guid runId, string shardId, CancellationToken cancellationToken);

    /// <summary>
    /// Shares the job row until the transaction ends, then reads the lease again: no claim and no expiry can
    /// supersede <see cref="AgentJob.LiveEpoch"/> before the caller commits. Take any lock on the run row first.
    /// </summary>
    ValueTask<AgentJob?> LockAsync(Guid identityId, Guid runId, Guid jobId, CancellationToken cancellationToken);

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

/// <summary>Reads the agent identity a request principal carries.</summary>
public static class AgentCaller
{
    /// <summary>The service identity of an agent caller; null for every other caller.</summary>
    public static Guid? IdentityId(IRequestPrincipal? principal) =>
        principal is { Kind: PrincipalKind.Agent } && Guid.TryParse(principal.CredentialId, out var identityId)
            ? identityId
            : null;
}
