using System.Net.Mime;
using System.Security.Cryptography;
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// The writer of server-produced <c>patch</c> artifacts. The object is written first and under the input-form key,
/// so a patch whose transaction never commits is an unreferenced object the orphan sweep recognises and removes.
/// </summary>
internal sealed class PatchArtifactWriter(
    IObjectStorageWriter storage,
    ITenantDbContextFactory<EvidenceDbContext> contexts,
    IOutboxWriter outbox) : IPatchArtifactWriter
{
    /// <inheritdoc />
    public async Task<StoredPatchFile> StoreAsync(
        Guid orgId,
        Guid projectId,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken)
    {
        // The kind's platform cap: no project row is read here, because this call runs with no tenant scope open.
        var cap = ArtifactKindDefaults.All[ArtifactKind.Patch].MaxBytes;
        ArgumentOutOfRangeException.ThrowIfZero(content.Length, nameof(content));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(content.Length, cap, nameof(content));

        var artifactId = Guid.CreateVersion7();
        var objectKey = ArtifactKeyMinter.Input(orgId, projectId, artifactId);
        var checksum = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content.Span));

        await storage
            .PutAsync(objectKey, content, MediaTypeNames.Application.Json, cancellationToken)
            .ConfigureAwait(false);

        return new StoredPatchFile(artifactId, orgId, projectId, objectKey, checksum, content.Length);
    }

    /// <inheritdoc />
    public async Task RecordAsync(StoredPatchFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);

        await using var context = contexts.Create();

        context.Artifacts.Add(Artifact.CreatePatch(
            file.ArtifactId, file.OrgId, file.ProjectId, file.ObjectKey, file.Bytes, file.Checksum));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await ArtifactSecretScanQueue.EnqueueAsync(outbox, file.ArtifactId, cancellationToken).ConfigureAwait(false);
    }
}
