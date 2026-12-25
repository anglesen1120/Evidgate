using System.Text.Json.Serialization;

namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>The answer of a claim.</summary>
/// <param name="Job">The job now leased to the caller, or null when its pool has nothing to do.</param>
public sealed record JobClaimDto(ClaimedJobDto? Job);

/// <summary>A job leased to one agent.</summary>
/// <param name="JobId">The job.</param>
/// <param name="LeaseId">The lease every heartbeat names.</param>
/// <param name="Epoch">The fencing epoch of this lease; a later claim of the job has a higher one.</param>
/// <param name="ExpiresAt">When the lease ends unless a heartbeat extends it.</param>
/// <param name="HeartbeatIntervalSeconds">How often to send a heartbeat.</param>
/// <param name="JobSpec">The <c>jobspec.v1</c> document the agent executes.</param>
public sealed record ClaimedJobDto(
    Guid JobId,
    Guid LeaseId,
    int Epoch,
    DateTimeOffset ExpiresAt,
    int HeartbeatIntervalSeconds,
    [property: JsonConverter(typeof(RawJsonTextConverter))] string JobSpec);

/// <summary>Body of the heartbeat route, for the served document; the route reads the bytes itself.</summary>
/// <param name="LeaseId">The lease the claim answered.</param>
/// <param name="Epoch">The epoch the claim answered.</param>
/// <param name="Status"><c>running</c> or <c>finished</c>; absent only extends the lease.</param>
public sealed record JobHeartbeatRequest(Guid LeaseId, int Epoch, string? Status);

/// <summary>The answer of an accepted heartbeat.</summary>
/// <param name="JobId">The job.</param>
/// <param name="LeaseId">The lease.</param>
/// <param name="Epoch">The epoch of the lease.</param>
/// <param name="State">The job's state: <c>leased</c>, <c>running</c> or <c>finished</c>.</param>
/// <param name="ExpiresAt">When the lease ends unless a later heartbeat extends it.</param>
public sealed record JobHeartbeatDto(Guid JobId, Guid LeaseId, int Epoch, string State, DateTimeOffset ExpiresAt);
