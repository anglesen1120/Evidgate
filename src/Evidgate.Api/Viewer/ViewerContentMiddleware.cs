using Evidgate.Api.Ingress;
using Evidgate.Api.Management;
using Evidgate.Modules.Evidence.Application.Viewer;
using Evidgate.Modules.Evidence.Domain;
using Microsoft.Extensions.Options;

namespace Evidgate.Api.Viewer;

/// <summary>
/// The whole surface of the content host. A request whose <c>Host</c> names the content origin ends here: it is one
/// report or trace addressed by its token, or a bare 404; no other route, cookie or <c>Authorization</c> header
/// exists on that name, and only a trace answers CORS. Every other host goes on to the application, where the path
/// is not mapped.
/// </summary>
internal sealed partial class ViewerContentMiddleware(
    RequestDelegate next,
    IOptions<ViewerOptions> options,
    ViewerStreamLimiter streams,
    IngressLimiter ingress,
    ILogger<ViewerContentMiddleware> logger)
{
    private const int RetryAfterSeconds = 5;

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return !ManagementPortMiddleware.IsManagement(context)
            && options.Value.ContentUri is { } origin
            && IsContentHost(context.Request.Host, origin)
                ? ServeAsync(context, origin)
                : next(context);
    }

    /// <summary>
    /// Whether the <c>Host</c> names the content origin, ignoring case and a trailing dot. The port does not take
    /// part here: cookies ignore ports, so the whole name is the content surface.
    /// </summary>
    internal static bool IsContentHost(HostString host, Uri origin) =>
        host.Host.AsSpan().TrimEnd('.').Trim("[]").Equals(origin.IdnHost, StringComparison.OrdinalIgnoreCase);

    private async Task ServeAsync(HttpContext context, Uri origin)
    {
        var request = context.Request;
        var headers = context.Response.Headers;
        headers.CacheControl = "no-store";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";

        var port = request.Host.Port ?? (origin.Scheme == Uri.UriSchemeHttps ? 443 : 80);
        if (!HttpMethods.IsGet(request.Method) || port != origin.Port || ArtifactOf(request.Path) is not { } artifactId)
        {
            Refuse(context, StatusCodes.Status404NotFound);
            return;
        }

        // Anonymous, so it spends the per-address budget like every anonymous route without a limiter of its own.
        if (ingress.Refuse(IngressPolicy.Anonymous, IngressAdmission.AddressOf(ingress, context)) is { } refusal)
        {
            RetryLater(context, refusal.Status, refusal.RetryAfterSeconds);
            return;
        }

        var source = context.RequestServices.GetRequiredService<ViewerContentSource>();
        var token = request.Query[ViewerAddresses.TokenParameter] is { Count: 1 } values ? values[0] : null;
        if (source.Authorize(artifactId, token) is not { } claims)
        {
            Refuse(context, StatusCodes.Status404NotFound);
            return;
        }

        using var lease = streams.Acquire(claims.OrgId);
        if (!lease.IsAcquired)
        {
            RetryLater(context, StatusCodes.Status503ServiceUnavailable, RetryAfterSeconds);
            return;
        }

        await StreamAsync(context, source, claims).ConfigureAwait(false);
    }

    private async Task StreamAsync(HttpContext context, ViewerContentSource source, ViewerClaims claims)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        limit.CancelAfter(TimeSpan.FromSeconds(options.Value.StreamTimeoutSeconds));
        try
        {
            var content = await source.OpenAsync(claims, limit.Token).ConfigureAwait(false);
            if (content is null)
            {
                Refuse(context, StatusCodes.Status404NotFound);
                return;
            }

            await using (content)
            {
                if (claims.Kind == ArtifactKind.Trace)
                {
                    // Without a viewer origin nobody may read it across origins, so it is not served at all.
                    if (options.Value.TraceOriginOf(claims.ArtifactId) is not { } viewer)
                    {
                        Refuse(context, StatusCodes.Status404NotFound);
                        return;
                    }

                    await TraceDownload.WriteAsync(context, content, viewer, limit.Token).ConfigureAwait(false);
                }
                else if (!await ReportDocument
                    .WriteAsync(context.Response, content, options.Value.AppSource!, limit.Token)
                    .ConfigureAwait(false))
                {
                    Refuse(context, StatusCodes.Status404NotFound);
                }
            }
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            // The client left or the time limit passed. A part-written page must not look complete.
            context.Abort();
        }
        catch (Exception exception)
        {
            // Only the type: a message or stack could carry the address, and this surface answers without detail.
            LogStreamFailed(exception.GetType().Name);
            if (context.Response.HasStarted)
            {
                context.Abort();
            }
            else
            {
                RetryLater(context, StatusCodes.Status503ServiceUnavailable, RetryAfterSeconds);
            }
        }
    }

    /// <summary>The artifact of the one path this host serves, <c>/{artifact_id}</c>; otherwise null.</summary>
    internal static Guid? ArtifactOf(PathString path) =>
        path.Value is { Length: 37 } value && value[0] == '/' && Guid.TryParseExact(value.AsSpan(1), "D", out var id)
            ? id
            : null;

    private static void Refuse(HttpContext context, int status)
    {
        context.Response.StatusCode = status;
        context.Response.ContentLength = 0;
        context.Response.Headers.ContentSecurityPolicy = ReportDocument.StrictPolicy;
    }

    private static void RetryLater(HttpContext context, int status, int seconds)
    {
        Refuse(context, status);
        context.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    [LoggerMessage(EventId = 1260, Level = LogLevel.Warning, Message = "A viewer stream failed: {Failure}")]
    private partial void LogStreamFailed(string failure);
}
