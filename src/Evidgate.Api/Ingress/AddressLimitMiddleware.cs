using Evidgate.Api.OperatorIngress;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Sessions.Http;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Api.Ingress;

/// <summary>Marks an anonymous route that has no limiter of its own, so it spends the per-address budget.</summary>
internal sealed class AnonymousBudgetMetadata
{
    public static readonly AnonymousBudgetMetadata Instance = new();
}

/// <summary>
/// The per-address budgets, applied before anything looks a credential up: anonymous routes without their own
/// limiter, and addresses that keep presenting credentials the Api refuses. Health, metrics and operator routes are
/// never limited here.
/// </summary>
internal sealed class AddressLimitMiddleware(RequestDelegate next, IngressLimiter limiter)
{
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var path = context.Request.Path;
        if (path.StartsWithSegments("/internal", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/metrics", StringComparison.OrdinalIgnoreCase)
            || OperatorIngressMiddleware.IsOperatorPath(path))
        {
            return next(context);
        }

        if (context.GetEndpoint()?.Metadata.GetMetadata<AnonymousBudgetMetadata>() is not null
            && limiter.Refuse(IngressPolicy.Anonymous, Partition(context)) is { } anonymous)
        {
            return IngressAdmission.WriteRefusalAsync(context, anonymous);
        }

        if (!PresentsCredential(context.Request))
        {
            return next(context);
        }

        var partition = Partition(context);
        if (limiter.Refuse(IngressPolicy.AuthFailure, partition, permits: 0) is { } exhausted)
        {
            return IngressAdmission.WriteRefusalAsync(context, exhausted);
        }

        // Charged when the answer is known. An unrecognized credential may be answered 400 or 422 before the 401.
        context.Response.OnStarting(() =>
        {
            if (context.Response.StatusCode == StatusCodes.Status401Unauthorized || IngressAdmission.EndedUnauthenticated(context))
            {
                limiter.Charge(IngressPolicy.AuthFailure, partition);
            }

            return Task.CompletedTask;
        });

        return next(context);
    }

    private static bool PresentsCredential(HttpRequest request) =>
        request.Headers.ContainsKey(HeaderNames.Authorization) || request.Cookies.ContainsKey(SessionCookieNames.Session);

    private string Partition(HttpContext context) => limiter.AddressPartition(ClientIp.LimiterKey(context));
}
