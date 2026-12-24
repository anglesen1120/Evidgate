using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Canonicalization;

namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>One component of a release, as the component-set hash sees it.</summary>
/// <param name="ComponentKey">The component key, unique within the release.</param>
/// <param name="Label">The free build label, when the component names one.</param>
/// <param name="Digest">The build digest, when the component pins one.</param>
/// <param name="EnvironmentRevisionId">The environment revision, when the component names one.</param>
public sealed record ReleaseComponentSetMember(
    [property: JsonPropertyName("component_key")] string ComponentKey,
    [property: JsonPropertyName("label")] string? Label,
    [property: JsonPropertyName("digest")] string? Digest,
    [property: JsonPropertyName("environment_revision_id")] Guid? EnvironmentRevisionId);

/// <summary>
/// The one hash of a release's component set. Evidence pins it when it is frozen and a later reader recomputes it, so
/// it covers what the components are and nothing else: no timestamp, row id or display order.
/// </summary>
public static class ReleaseComponentSet
{
    /// <summary>
    /// <c>sha256:&lt;hex&gt;</c> over the RFC 8785 form of the components in ordinal key order; an absent member is
    /// written as null.
    /// </summary>
    /// <param name="components">The components, in any order.</param>
    public static string Hash(IEnumerable<ReleaseComponentSetMember> components)
    {
        ArgumentNullException.ThrowIfNull(components);
        return CanonicalHash.Compute(JsonSerializer.Serialize(
            components.OrderBy(component => component.ComponentKey, StringComparer.Ordinal)));
    }
}

/// <summary>A release's component set and whether it is still open to change.</summary>
/// <param name="Active">True when the release is active, so its components are final.</param>
/// <param name="Components">Every component of the release.</param>
public sealed record ReleaseComponents(bool Active, IReadOnlyList<ReleaseComponentSetMember> Components)
{
    /// <summary>The release's name; customer text.</summary>
    public string Name { get; init; } = string.Empty;
}

/// <summary>Reads a release's component set inside the caller's tenant transaction.</summary>
public interface IReleaseComponentSetReader
{
    /// <summary>
    /// The components of a release of the given project, or null when the id names none that project can see: unknown,
    /// another tenant's and a sibling project's are one answer.
    /// </summary>
    /// <param name="releaseId">The release.</param>
    /// <param name="projectId">The project the release must belong to.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<ReleaseComponents?> FindAsync(Guid releaseId, Guid projectId, CancellationToken cancellationToken);
}
