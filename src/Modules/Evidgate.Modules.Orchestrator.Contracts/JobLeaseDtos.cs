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
/// <param name="ProducerId">The producer id the agent's events, artifacts and finalize send under: its shard id.</param>
/// <param name="Shard">The 1-based shard index: the <c>shard</c> a finalize body compares against.</param>
/// <param name="ManifestHash">The <c>sha256:</c> hash of the manifest the run was created from.</param>
/// <param name="DisabledKinds">The artifact kinds the run's capture document switched off, sorted; empty when none.</param>
/// <param name="AttemptOffset">The highest attempt number already recorded for this shard; the next attempt adds to it.</param>
public sealed record ClaimedJobDto(
    Guid JobId,
    Guid LeaseId,
    int Epoch,
    DateTimeOffset ExpiresAt,
    int HeartbeatIntervalSeconds,
    [property: JsonConverter(typeof(RawJsonTextConverter))] string JobSpec,
    string ProducerId,
    int Shard,
    string ManifestHash,
    IReadOnlyList<string> DisabledKinds,
    int AttemptOffset);

/// <summary>The answer of a hosted claim.</summary>
/// <param name="Job">The job now leased to the caller, or null when no hosted job can be handed out.</param>
public sealed record HostedJobClaimDto(HostedClaimedJobDto? Job);

/// <summary>A job leased to Evidgate's hosted worker.</summary>
/// <param name="JobId">The job.</param>
/// <param name="LeaseId">The lease every heartbeat names.</param>
/// <param name="Epoch">The fencing epoch of this lease.</param>
/// <param name="ExpiresAt">When the lease ends unless a heartbeat extends it.</param>
/// <param name="HeartbeatIntervalSeconds">How often to send a heartbeat.</param>
/// <param name="JobSpec">The stored <c>jobspec.v2</c> document the worker executes, unchanged.</param>
/// <param name="ProducerId">The producer id the worker's events, artifacts and finalize send under: its shard id.</param>
/// <param name="Shard">The 1-based shard index: the <c>shard</c> a finalize body compares against.</param>
/// <param name="ManifestHash">The <c>sha256:</c> hash of the manifest the run was created from.</param>
/// <param name="DisabledKinds">The artifact kinds the run's capture document switched off, sorted; empty when none.</param>
/// <param name="AttemptOffset">The highest attempt number already recorded for this shard.</param>
/// <param name="JobSpecHash">The <c>sha256:</c> hash of <paramref name="JobSpec"/>.</param>
/// <param name="ProjectId">The run's project.</param>
/// <param name="ScriptId">The generated script whose pinned revision the worker reads.</param>
/// <param name="JobToken">The token for every later request about this job.</param>
/// <param name="JobTokenExpiresAt">When <paramref name="JobToken"/> stops working.</param>
public sealed record HostedClaimedJobDto(
    Guid JobId,
    Guid LeaseId,
    int Epoch,
    DateTimeOffset ExpiresAt,
    int HeartbeatIntervalSeconds,
    [property: JsonConverter(typeof(RawJsonTextConverter))] string JobSpec,
    string ProducerId,
    int Shard,
    string ManifestHash,
    IReadOnlyList<string> DisabledKinds,
    int AttemptOffset,
    string JobSpecHash,
    Guid ProjectId,
    Guid ScriptId,
    string JobToken,
    DateTimeOffset JobTokenExpiresAt);

/// <summary>Body of the heartbeat route, for the served document; the route reads the bytes itself.</summary>
/// <param name="LeaseId">The lease the claim answered.</param>
/// <param name="Epoch">The epoch the claim answered.</param>
/// <param name="Status"><c>running</c> or <c>finished</c>; absent only extends the lease.</param>
/// <param name="Reason">Why the job ended, one of a closed list; allowed only with <c>finished</c>.</param>
public sealed record JobHeartbeatRequest(Guid LeaseId, int Epoch, string? Status, string? Reason);

/// <summary>The answer of an accepted heartbeat.</summary>
/// <param name="JobId">The job.</param>
/// <param name="LeaseId">The lease.</param>
/// <param name="Epoch">The epoch of the lease.</param>
/// <param name="State">The job's state: <c>leased</c>, <c>running</c>, <c>finished</c> or <c>canceled</c>.</param>
/// <param name="ExpiresAt">When the lease ends unless a later heartbeat extends it.</param>
/// <param name="Reason">The stored reason of a finished job, omitted when none was given; <c>hosted_stopped</c> with
/// <c>canceled</c>.</param>
public sealed record JobHeartbeatDto(
    Guid JobId,
    Guid LeaseId,
    int Epoch,
    string State,
    DateTimeOffset ExpiresAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason);
