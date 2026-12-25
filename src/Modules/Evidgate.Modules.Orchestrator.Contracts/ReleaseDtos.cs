using System.Text.Json.Serialization;

namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>The 201 body of <c>POST /v1/projects/{p}/releases</c>: the id of the declared release.</summary>
/// <param name="ReleaseId">The new release's id.</param>
public sealed record ReleaseCreated(Guid ReleaseId);

/// <summary>
/// The 200 body of <c>GET /v1/releases/{id}</c>: the header, the component rows in <c>component_key</c> order, and the
/// stored bindings in <c>created_at, id</c> order. Three statements and no join across modules.
/// </summary>
/// <param name="ReleaseId">The release's id.</param>
/// <param name="ProjectId">The project the release belongs to.</param>
/// <param name="Name">The declaration's name.</param>
/// <param name="State"><c>draft</c> or <c>active</c>.</param>
/// <param name="CreatedBy">The audit actor that declared it (<c>&lt;type&gt;:&lt;id&gt;</c>).</param>
/// <param name="CreatedAt">When the declaration was stored.</param>
/// <param name="Version">The optimistic-concurrency token of the row.</param>
/// <param name="Components">Every component, ordered by <c>component_key</c>.</param>
/// <param name="BoundRuns">Every stored binding of this release, ordered by <c>created_at</c> then id — insertion order, never recency.</param>
public sealed record ReleaseDetail(
    Guid ReleaseId,
    Guid ProjectId,
    string Name,
    string State,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    int Version,
    IReadOnlyList<ReleaseComponentDetail> Components,
    IReadOnlyList<ReleaseBoundRun> BoundRuns);

/// <summary>
/// One component of a release: the key, and the free build label, the digest it was built at and the environment
/// revision it was built for. Each of the three is left out of the body when the component has none, so a release
/// declared before labels existed reads back byte for byte as it always did.
/// </summary>
/// <param name="ComponentKey">The component's key inside its release.</param>
/// <param name="Label">The free build label the declaration named, if any. Never matched against a run.</param>
/// <param name="Digest">The build digest, <c>sha256:</c> + 64 lower-case hex. A build identifier, never a secret.</param>
/// <param name="EnvironmentRevisionId">The environment revision the digest was built for.</param>
public sealed record ReleaseComponentDetail(
    string ComponentKey,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Label,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Digest,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? EnvironmentRevisionId);

/// <summary>
/// One row of <c>GET /v1/projects/{p}/releases</c>: the header and component count, plus, for a caller holding
/// <c>decision:read</c>, the state of the release's stored decision. Without that permission the three decision members
/// are null and Policy is never asked, so a null never claims a release is pending when it only may not be read.
/// </summary>
/// <param name="ReleaseId">The release's id.</param>
/// <param name="Name">The declaration's name.</param>
/// <param name="State"><c>draft</c> or <c>active</c>.</param>
/// <param name="CreatedAt">When the declaration was stored.</param>
/// <param name="ComponentCount">How many components the release declares.</param>
/// <param name="DecisionStatus"><c>pending</c> without a stored aggregate, <c>aggregated</c> with one; null without <c>decision:read</c>.</param>
/// <param name="Decision"><c>PASS</c>, <c>FAIL</c> or <c>INCONCLUSIVE</c> from the newest stored aggregate; null while pending or without <c>decision:read</c>.</param>
/// <param name="Completeness"><c>complete</c> or <c>incomplete</c> from the newest stored aggregate; null while pending or without <c>decision:read</c>.</param>
public sealed record ReleaseSummary(
    Guid ReleaseId,
    string Name,
    string State,
    DateTimeOffset CreatedAt,
    int ComponentCount,
    string? DecisionStatus,
    string? Decision,
    string? Completeness);

/// <summary>The 200 body of <c>GET /v1/projects/{p}/releases</c>: a keyset page newest first.</summary>
/// <param name="Items">Releases in <c>(created_at desc, id desc)</c> order.</param>
/// <param name="NextCursor">Opaque cursor, or null on the last page.</param>
public sealed record ReleasePage(IReadOnlyList<ReleaseSummary> Items, string? NextCursor);
