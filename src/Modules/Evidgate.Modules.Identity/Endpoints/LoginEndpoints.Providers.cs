using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Login;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Identity.Endpoints;

public static partial class LoginEndpoints
{
    /// <summary>The client-address limiter key of <c>providers</c>, a budget of its own inside the one login window.</summary>
    private const string ProvidersLimiterPrefix = "login-providers:";

    /// <summary>Limiter units one <c>providers</c> call spends; it makes no outbound call, so it is the cheapest route.</summary>
    private const int ProvidersCost = 1;

    /// <summary>
    /// <c>GET /v1/auth/providers</c>: the sign-in providers this deployment has configured, so the sign-in page
    /// can offer exactly those. The names come from the registered providers' own configuration state — no
    /// database read, no outbound call — and from the closed set the providers declare, so the body carries
    /// no tenant id, client id, URL or reason. Anonymous and pre-tenant like the rest of the group; throttled
    /// from the unauthenticated login budget; never cached.
    /// </summary>
    private static async Task<Result> ProvidersAsync(
        HttpContext context,
        IEnumerable<ILoginProvider> providers,
        ExchangeRateLimiter limiter,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(limiter);

        context.Response.Headers.CacheControl = NoStore;

        if (await ThrottleAsync(context, limiter, ProvidersLimiterPrefix + ClientIp.LimiterKey(context), ProvidersCost, cancellationToken)
                .ConfigureAwait(false) is { } throttled)
        {
            return Result.Failure(throttled);
        }

        return Result.Success(new LoginProvidersResponse(LoginProviderCatalog.ConfiguredNames(providers)));
    }
}

/// <summary>The answer of <c>GET /v1/auth/providers</c>.</summary>
/// <param name="Providers">The configured sign-in providers, each one of the closed set (<c>google</c>, <c>entra</c>).</param>
internal sealed record LoginProvidersResponse(string[] Providers);
