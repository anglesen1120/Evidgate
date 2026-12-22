using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Ci;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Api.Endpoints;

/// <summary>
/// The edge of the anonymous shared-report read: every answer carries the no-store, no-index, no-referrer headers, and
/// the route spends one unit of the report-share budget per client address before any token lookup, so a good and a
/// bad token are throttled alike. Registered before <see cref="ResultEndpointFilter"/>: a refusal here is rendered
/// through the same envelope mapping.
/// </summary>
/// <param name="limiter">The shared PostgreSQL window store.</param>
internal sealed class ReportShareEndpointFilter(ExchangeRateLimiter limiter) : IEndpointFilter
{
    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var http = context.HttpContext;
        http.Response.Headers[HeaderNames.CacheControl] = "no-store";
        http.Response.Headers["X-Robots-Tag"] = "noindex";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";

        var throttled = await RateLimitGate.AcquireAsync(
            http,
            limiter,
            RateSurface.ReportShare,
            "ip:" + ClientIp.LimiterKey(http),
            cost: 1,
            "too many shared report reads; retry later",
            http.RequestAborted).ConfigureAwait(false);

        return throttled is { } error
            ? Result.Failure(error).ToHttpResult(http)
            : await next(context).ConfigureAwait(false);
    }
}
