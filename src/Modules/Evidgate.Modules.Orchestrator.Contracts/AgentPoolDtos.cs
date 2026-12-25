using System.Text.Json;
using System.Text.Json.Serialization;

namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>One agent pool of an organization.</summary>
/// <param name="Id">The pool.</param>
/// <param name="PoolKey">The key unique in the organization; it never changes.</param>
/// <param name="ConcurrencyCap">How many jobs the pool may run at once; the job claim does not enforce it yet.</param>
/// <param name="Capability">The <c>capability.v1</c> document, as stored.</param>
/// <param name="State"><c>active</c> or <c>disabled</c>.</param>
/// <param name="Version">The row version, also the <c>ETag</c>.</param>
/// <param name="CreatedAt">When the pool was created.</param>
/// <param name="UpdatedAt">When the pool last changed.</param>
public sealed record AgentPoolDto(
    Guid Id,
    string PoolKey,
    int ConcurrencyCap,
    [property: JsonConverter(typeof(RawJsonTextConverter))] string Capability,
    string State,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>One page of an organization's pools, oldest first.</summary>
/// <param name="Items">The pools.</param>
/// <param name="NextCursor">The cursor of the next page, or null on the last.</param>
public sealed record AgentPoolPage(IReadOnlyList<AgentPoolDto> Items, string? NextCursor);

/// <summary>Body of the create route, for the served document; the route reads the bytes itself.</summary>
public sealed record AgentPoolCreateRequest(string PoolKey, int ConcurrencyCap, JsonElement Capability);

/// <summary>Body of the change route, for the served document; an absent member is unchanged.</summary>
public sealed record AgentPoolPatchRequest(int? ConcurrencyCap, JsonElement? Capability, string? State);
