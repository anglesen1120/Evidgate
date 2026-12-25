using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Domain;

namespace Evidgate.Modules.Evidence.Application.Artifacts;

/// <summary><see cref="ISnapshotArtifactReader"/> over the ambient tenant scope and the object store.</summary>
internal sealed class SnapshotArtifactReader(ITenantDb db, IObjectStorage storage) : ISnapshotArtifactReader
{
    private const string Sql = """
        select state as "State",
               scan_state as "ScanState",
               media_type as "MediaType",
               bytes as "Bytes",
               checksum as "Checksum",
               object_key as "ObjectKey"
          from public.artifact
         where id = @artifact_id
           and project_id = @project_id
           and org_id = @org_id
           and kind = @kind
        """;

    /// <inheritdoc />
    public Task<SnapshotArtifact?> FindAsync(
        Guid orgId,
        Guid projectId,
        Guid artifactId,
        CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<SnapshotArtifact>(
            Sql,
            new { artifact_id = artifactId, project_id = projectId, org_id = orgId, kind = ArtifactKind.A11ySnapshot },
            cancellationToken);

    /// <inheritdoc />
    public async Task<byte[]?> FetchAsync(SnapshotArtifact artifact, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        try
        {
            return await BoundedObjectRead.FetchAsync(storage, artifact.ObjectKey, maxBytes, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or IOException
            || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // The store lets a dropped connection or its own timeout through unwrapped. An outline is optional, so
            // that is "no bytes" here; other readers of the shared fetch keep failing and retry.
            return null;
        }
    }
}
