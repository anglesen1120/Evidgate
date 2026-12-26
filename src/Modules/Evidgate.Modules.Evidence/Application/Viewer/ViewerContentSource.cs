using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Application.Artifacts;
using Evidgate.Modules.Evidence.Domain;

namespace Evidgate.Modules.Evidence.Application.Viewer;

/// <summary>Which stored artifact may open as a page. Issuing and serving both ask here.</summary>
internal static class ViewableReport
{
    private const string MediaType = "text/html";

    /// <summary>
    /// A ready HTML raw report the secret scan has not flagged. A flagged one is refused to everybody, because the
    /// serving side has no caller whose permission it could ask; downloading it stays as before.
    /// </summary>
    internal static bool Allows(ArtifactReadRow row) =>
        !row.ContentGated
        && string.Equals(row.Kind, ArtifactKind.RawReport, StringComparison.Ordinal)
        && string.Equals(row.MediaType.Split(';')[0].Trim(), MediaType, StringComparison.OrdinalIgnoreCase)
        && string.Equals(row.State, ArtifactState.Ready, StringComparison.Ordinal)
        && row.ScanState is ArtifactScanState.Clean or ArtifactScanState.Pending;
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
            || !ViewableReport.Allows(row)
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
