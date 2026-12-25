using System.Diagnostics;
using Evidgate.Modules.Evidence.Application.Viewer;
using Evidgate.Modules.Identity.Login;
using Microsoft.Extensions.Options;

namespace Evidgate.Api.Viewer;

/// <summary>Keeps the viewer token, which travels in the query, out of traces.</summary>
internal static class ViewerTraceRedaction
{
    /// <summary>
    /// Takes the query off the span of a viewer request: any request on the content host, and on any host a path of
    /// the viewer's shape, so an address sent to the wrong name does not leave its token behind either.
    /// </summary>
    internal static void Redact(Activity activity, HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var origin = request.HttpContext.RequestServices.GetRequiredService<IOptions<ViewerOptions>>().Value.ContentUri;
        if (ViewerContentMiddleware.ArtifactOf(request.Path) is not null
            || (origin is not null && ViewerContentMiddleware.IsContentHost(request.Host, origin)))
        {
            LoginTraceRedaction.StripQuery(activity);
        }
    }
}
