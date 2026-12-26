using Evidgate.BuildingBlocks.ObjectStorage;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Api.Viewer;

/// <summary>
/// How a stored trace goes on the wire: the stored bytes as a file, never a page, readable across origins only by the
/// viewer its address was issued for.
/// </summary>
internal static class TraceDownload
{
    internal static Task WriteAsync(
        HttpContext context,
        ObjectReadHandle content,
        string viewerOrigin,
        CancellationToken cancellationToken)
    {
        var response = context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "application/zip";
        response.ContentLength = content.Length;

        var headers = response.Headers;
        headers.ContentDisposition = "attachment; filename=\"trace.zip\"";
        headers.ContentSecurityPolicy = ReportDocument.StrictPolicy;
        headers.AcceptRanges = "none";
        headers.Vary = HeaderNames.Origin;

        // One exact origin, never a wildcard and never with credentials; any other reader gets no permission.
        if (context.Request.Headers.Origin is [var origin]
            && string.Equals(origin, viewerOrigin, StringComparison.Ordinal))
        {
            headers.AccessControlAllowOrigin = viewerOrigin;
        }

        return content.Content.CopyToAsync(response.Body, cancellationToken);
    }
}
