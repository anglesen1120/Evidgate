using System.Net.Mime;

namespace Evidgate.Modules.Evidence.Domain;

internal sealed partial class Artifact
{
    /// <summary>
    /// A healing patch the server wrote itself: a <c>ready</c> project row with no run, so it never enters a run's
    /// frozen evidence, and no owner, so no upload route can address it. Its masking scan is still pending.
    /// </summary>
    /// <param name="id">The artifact's own UUIDv7 id.</param>
    /// <param name="orgId">The owning organization.</param>
    /// <param name="projectId">The owning project.</param>
    /// <param name="objectKey">The input-form key the bytes were written under.</param>
    /// <param name="bytes">The size written.</param>
    /// <param name="checksum">The content address of the bytes, <c>sha256:&lt;64 hex&gt;</c>.</param>
    public static Artifact CreatePatch(
        Guid id,
        Guid orgId,
        Guid projectId,
        string objectKey,
        long bytes,
        string checksum) =>
        new(
            id,
            orgId,
            projectId,
            runId: null,
            executionKey: null,
            attemptNo: null,
            ArtifactKind.Patch,
            objectKey,
            MediaTypeNames.Application.Json,
            checksum,
            ArtifactSensitivity.ForKind(ArtifactKind.Patch),
            bytes: bytes,
            scanState: ArtifactScanState.Pending,
            state: ArtifactState.Ready);
}
