using Evidgate.Api.Ingress;
using Evidgate.Api.Management;
using Evidgate.Modules.Evidence.Application.Viewer;
using Microsoft.Extensions.Options;

namespace Evidgate.Api.Viewer;

/// <summary>
/// The whole surface of the trace viewer's domain: the base host and every name below it end here. One label of 32
/// hex digits gets the viewer's static files, anything else a bare 404. No route of the application, cookie,
/// <c>Authorization</c> header or tenant data exists on these names, so nothing here is looked up.
/// </summary>
internal sealed class TraceViewerMiddleware(
    RequestDelegate next,
    IOptions<ViewerOptions> options,
    IngressLimiter ingress)
{
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return !ManagementPortMiddleware.IsManagement(context)
            && options.Value.TraceUri is { } origin
            && IsViewerDomain(context.Request.Host, origin)
                ? ServeAsync(context, origin)
                : next(context);
    }

    /// <summary>Whether the <c>Host</c> is the base host or any name below it, ignoring case and a trailing dot.</summary>
    internal static bool IsViewerDomain(HostString host, Uri origin)
    {
        var name = host.Host.AsSpan().TrimEnd('.');
        var domain = origin.IdnHost.AsSpan();

        return name.EndsWith(domain, StringComparison.OrdinalIgnoreCase)
            && (name.Length == domain.Length || name[name.Length - domain.Length - 1] == '.');
    }

    /// <summary>
    /// Whether the <c>Host</c> is one viewer name: 32 hex digits, a dot and the base host. A trailing dot is another
    /// origin to a browser, so it is not one.
    /// </summary>
    internal static bool IsViewerHost(HostString host, Uri origin)
    {
        const int Label = 32;
        var name = host.Host.AsSpan();

        return name.Length == Label + 1 + origin.IdnHost.Length
            && name[Label] == '.'
            && name[(Label + 1)..].Equals(origin.IdnHost, StringComparison.OrdinalIgnoreCase)
            && Guid.TryParseExact(name[..Label], "N", out _);
    }

    private async Task ServeAsync(HttpContext context, Uri origin)
    {
        var request = context.Request;
        var headers = context.Response.Headers;
        headers.CacheControl = "no-store";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";

        var port = request.Host.Port ?? (origin.Scheme == Uri.UriSchemeHttps ? 443 : 80);
        if (!HttpMethods.IsGet(request.Method)
            || port != origin.Port
            || !IsViewerHost(request.Host, origin)
            || request.Path.Value is not { } path)
        {
            Refuse(context, StatusCodes.Status404NotFound);
            return;
        }

        // Anonymous, so it spends the per-address budget like every anonymous route without a limiter of its own.
        if (ingress.Refuse(IngressPolicy.Anonymous, IngressAdmission.AddressOf(ingress, context)) is { } refusal)
        {
            Refuse(context, refusal.Status);
            headers.RetryAfter = refusal.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return;
        }

        if (TraceViewerFiles.Open(path) is not { } file)
        {
            Refuse(context, StatusCodes.Status404NotFound);
            return;
        }

        await using (file.Content)
        {
            var response = context.Response;
            response.ContentType = file.ContentType;
            response.ContentLength = file.Content.Length;
            headers.ContentSecurityPolicy = Policy();
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            // Names below one domain are one site; this keeps each trace's documents in their own agent cluster.
            headers["Origin-Agent-Cluster"] = "?1";
            await file.Content.CopyToAsync(response.Body, context.RequestAborted).ConfigureAwait(false);
        }
    }

    // Every source has a browser proof of the case that needs it. It is also the policy of the Service Worker script,
    // which governs the worker's own reads: hence connect-src names the content origin. Styles are inline because the
    // viewer's editors set them while they run; data: serves image previews and the blank snapshot frame.
    private string Policy() =>
        "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; "
        + "font-src 'self'; frame-src 'self' data:; worker-src 'self'; manifest-src 'self'; base-uri 'none'; form-action 'none'; "
        + $"connect-src 'self' {options.Value.ContentSource}; frame-ancestors 'none'";

    private static void Refuse(HttpContext context, int status)
    {
        context.Response.StatusCode = status;
        context.Response.ContentLength = 0;
        context.Response.Headers.ContentSecurityPolicy = ReportDocument.StrictPolicy;
    }
}
