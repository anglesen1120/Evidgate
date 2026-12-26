using System.Diagnostics;
using Evidgate.Modules.Evidence.Application.Viewer;
using Evidgate.Modules.Identity.Login;
using Microsoft.Extensions.Options;

namespace Evidgate.Api.Viewer;

/// <summary>Keeps the viewer token, which travels in the query, out of traces.</summary>
internal static class ViewerTraceRedaction
{
    /// <summary>
    /// Takes the query off the span of a viewer request: any request on the content host or the trace viewer's
    /// domain, and on any host a path of either shape, so an address sent to the wrong name does not leave its token
    /// behind either.
    /// </summary>
    internal static void Redact(Activity activity, HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var viewer = request.HttpContext.RequestServices.GetRequiredService<IOptions<ViewerOptions>>().Value;
        if (ViewerContentMiddleware.ArtifactOf(request.Path) is not null
            || request.Path == TraceViewerFiles.Page
            || (viewer.ContentUri is { } content && ViewerContentMiddleware.IsContentHost(request.Host, content))
            || (viewer.TraceUri is { } traces && TraceViewerMiddleware.IsViewerDomain(request.Host, traces)))
        {
            LoginTraceRedaction.StripQuery(activity);
        }
    }
}
