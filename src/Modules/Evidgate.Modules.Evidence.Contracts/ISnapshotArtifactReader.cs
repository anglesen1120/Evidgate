namespace Evidgate.Modules.Evidence.Contracts;

/// <summary>
/// What another module may know about one <c>a11y_snapshot</c> artifact, whatever its lifecycle state. The object key
/// is the only handle to the stored bytes.
/// </summary>
/// <param name="State">The artifact lifecycle state.</param>
/// <param name="ScanState">The secret-scan state.</param>
/// <param name="MediaType">The stored media type.</param>
/// <param name="Bytes">The stored (or, before completion, declared) length.</param>
/// <param name="Checksum">The content address <c>sha256:&lt;64 hex&gt;</c>.</param>
/// <param name="ObjectKey">The storage key of the final object.</param>
public sealed record SnapshotArtifact(
    string State,
    string ScanState,
    string MediaType,
    long? Bytes,
    string Checksum,
    string ObjectKey);

/// <summary>
/// The cross-module read of one accessibility outline: its metadata in the caller's tenant scope, and a bounded fetch
/// of its bytes outside any scope. The caller decides which states it may use.
/// </summary>
public interface ISnapshotArtifactReader
{
    /// <summary>Reads the metadata inside the caller's open tenant scope.</summary>
    /// <param name="orgId">The caller's tenant.</param>
    /// <param name="projectId">The project the artifact must belong to.</param>
    /// <param name="artifactId">The artifact.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The metadata, or null when there is no such outline in that project (one answer, no oracle).</returns>
    Task<SnapshotArtifact?> FindAsync(Guid orgId, Guid projectId, Guid artifactId, CancellationToken cancellationToken);

    /// <summary>
    /// Fetches the object once, bounded by <paramref name="maxBytes"/>. Opens no transaction and needs no scope.
    /// </summary>
    /// <param name="artifact">The metadata <see cref="FindAsync"/> returned.</param>
    /// <param name="maxBytes">The most bytes accepted.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The bytes, or null when the object is absent or the store refused the read.</returns>
    /// <exception cref="InvalidOperationException">The object is longer than <paramref name="maxBytes"/>.</exception>
    Task<byte[]?> FetchAsync(SnapshotArtifact artifact, long maxBytes, CancellationToken cancellationToken);
}
