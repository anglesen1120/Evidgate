using System.Security.Cryptography;
using Evidgate.Modules.Evidence.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// The one way Healing turns an outline artifact into data: a bounded fetch with no scope open, the content digest,
/// then the strict reading. It does not judge the scan state; the caller does.
/// </summary>
internal sealed class IncidentSnapshotLoader(ISnapshotArtifactReader artifacts, IRedactionPipeline redaction)
{
    /// <summary>The contract's <c>x-max-bytes</c>.</summary>
    internal const int MaxBytes = 256 * 1024;

    private static readonly string[] MediaTypesAccepted = ["application/json"];

    internal async ValueTask<IncidentSnapshotRead> LoadAsync(
        SnapshotArtifact artifact, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        if (artifact.Bytes > MaxBytes)
        {
            return IncidentSnapshotRead.Refused(IncidentSnapshotReason.TooLarge);
        }

        if (!MediaTypes.IsAllowed(MediaTypesAccepted, artifact.MediaType))
        {
            return IncidentSnapshotRead.Refused(IncidentSnapshotReason.Invalid);
        }

        byte[]? content;
        try
        {
            content = await artifacts.FetchAsync(artifact, MaxBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // The contract's signal for an object longer than the cap.
            return IncidentSnapshotRead.Refused(IncidentSnapshotReason.TooLarge);
        }

        if (content is null)
        {
            return IncidentSnapshotRead.Refused(IncidentSnapshotReason.FileUnavailable);
        }

        var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content));
        return string.Equals(digest, artifact.Checksum, StringComparison.OrdinalIgnoreCase)
            ? IncidentSnapshotDocument.Read(content, redaction, cancellationToken)
            : IncidentSnapshotRead.Refused(IncidentSnapshotReason.DigestMismatch);
    }
}
