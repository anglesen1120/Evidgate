using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Application.Artifacts;
using Evidgate.Modules.Evidence.Domain;

namespace Evidgate.Modules.Evidence.Application.Viewer;

/// <summary>The page a stored artifact opens in.</summary>
internal enum ArtifactView
{
    /// <summary>The HTML report on the content origin.</summary>
    Report,

    /// <summary>The Playwright trace viewer on the trace origin.</summary>
    Trace,
}

/// <summary>Which stored artifact may open in the browser. Listing, issuing and serving all ask here.</summary>
internal static class ViewableArtifact
{
    /// <summary>
    /// A ready HTML raw report or zipped trace the secret scan has not flagged. A flagged one is refused to
    /// everybody, because the serving side has no caller whose permission it could ask; downloading it stays as
    /// before. Says nothing about the caller's right to the content, nor whether an origin is configured.
    /// </summary>
    internal static ArtifactView? Of(string kind, string mediaType, string state, string? scanState)
    {
        if (!string.Equals(state, ArtifactState.Ready, StringComparison.Ordinal)
            || scanState is not (ArtifactScanState.Clean or ArtifactScanState.Pending))
        {
            return null;
        }

        var type = mediaType.AsSpan();
        var parameters = type.IndexOf(';');
        type = (parameters < 0 ? type : type[..parameters]).Trim();

        return kind switch
        {
            ArtifactKind.RawReport when type.Equals("text/html", StringComparison.OrdinalIgnoreCase) =>
                ArtifactView.Report,
            ArtifactKind.Trace when type.Equals("application/zip", StringComparison.OrdinalIgnoreCase) =>
                ArtifactView.Trace,
            _ => null,
        };
    }

    /// <summary>The page this row may open in for the caller it was read for.</summary>
    internal static ArtifactView? Of(ArtifactReadRow row) =>
        row.ContentGated ? null : Of(row.Kind, row.MediaType, row.State, row.ScanState);
}

/// <summary>
/// The serving side of a viewer address. The token names one artifact of one tenant; the row is then read again
/// under that tenant's row security, so what was deleted, unreadied or flagged since issuing is not served.
/// </summary>
internal sealed class ViewerContentSource(
    ViewerTokens tokens,
    ITenantScopeFactory scopes,
    ITenantDb db,
    IObjectStorageStreaming storage)
{
    /// <summary>The claims of a valid token issued for <paramref name="artifactId"/>; otherwise null.</summary>
    internal ViewerClaims? Authorize(Guid artifactId, string? token) =>
        tokens.Verify(token) is { } claims && claims.ArtifactId == artifactId ? claims : null;

    /// <summary>The stored bytes the claims name, or null when they may no longer be served.</summary>
    internal async Task<ObjectReadHandle?> OpenAsync(ViewerClaims claims, CancellationToken cancellationToken)
    {
        ArtifactReadRow? row;
        await using (await scopes
            .BeginAsync(claims.OrgId, claims.ProjectId, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false))
        {
            row = await ArtifactReadModel
                .ReadAsync(db, claims.ArtifactId, canReadSensitive: true, cancellationToken)
                .ConfigureAwait(false);
        }

        if (row is null
            || row.OrgId != claims.OrgId
            || row.ProjectId != claims.ProjectId
            || !string.Equals(row.Kind, claims.Kind, StringComparison.Ordinal)
            || ViewableArtifact.Of(row) is null
            || row.ObjectKey is null)
        {
            return null;
        }

        // The transaction is over: a store call never runs inside one.
        var content = await storage.OpenReadAsync(row.ObjectKey, cancellationToken).ConfigureAwait(false);
        if (content is not null && content.Length != row.Bytes)
        {
            await content.DisposeAsync().ConfigureAwait(false);
            return null;
        }

        return content;
    }
}
