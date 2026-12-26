namespace Evidgate.Modules.Evidence.Contracts;

/// <summary>A patch file already in object storage and not yet recorded.</summary>
/// <param name="ArtifactId">The id the artifact row will take.</param>
/// <param name="OrgId">The owning organization.</param>
/// <param name="ProjectId">The owning project.</param>
/// <param name="ObjectKey">The key the bytes were written under.</param>
/// <param name="Checksum"><c>sha256:&lt;hex&gt;</c> of the bytes.</param>
/// <param name="Bytes">The size of the file.</param>
public sealed record StoredPatchFile(
    Guid ArtifactId, Guid OrgId, Guid ProjectId, string ObjectKey, string Checksum, long Bytes);

/// <summary>
/// The server's writer of the <c>patch</c> kind, which no upload route accepts: a sensitive artifact of a project,
/// bound to no run. Storing and recording are two steps so that no storage call happens inside a transaction.
/// </summary>
public interface IPatchArtifactWriter
{
    /// <summary>
    /// Writes the bytes under a new object key and touches no database; call it with no tenant scope open. A file that
    /// is never recorded is removed by the orphan sweep.
    /// </summary>
    Task<StoredPatchFile> StoreAsync(
        Guid orgId, Guid projectId, ReadOnlyMemory<byte> content, CancellationToken cancellationToken);

    /// <summary>Records the ready artifact and queues its secret scan in the caller's tenant transaction.</summary>
    Task RecordAsync(StoredPatchFile file, CancellationToken cancellationToken);
}
