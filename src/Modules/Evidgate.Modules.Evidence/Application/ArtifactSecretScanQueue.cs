using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Outbox;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// Queues the masking scan of an artifact that just became <c>ready</c>, in the caller's tenant transaction. Every
/// writer of a ready artifact uses it, so the payload and the per-artifact key cannot differ between them.
/// </summary>
internal static class ArtifactSecretScanQueue
{
    /// <summary>Appends the one scan row of an artifact.</summary>
    /// <param name="outbox">The outbox of the caller's scope.</param>
    /// <param name="artifactId">The artifact to scan.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    public static Task EnqueueAsync(IOutboxWriter outbox, Guid artifactId, CancellationToken cancellationToken) =>
        outbox.EnqueueAsync(
            EvidenceTaskTypes.SecretScan,
            JsonSerializer.Serialize(new { artifact_id = artifactId }),
            "artifact",
            artifactId,
            $"evidence:artifact:{artifactId:D}:secret_scan",
            cancellationToken);
}
