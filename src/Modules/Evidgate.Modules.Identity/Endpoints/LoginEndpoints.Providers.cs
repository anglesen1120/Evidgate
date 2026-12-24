using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.MagicLink;
using Evidgate.Modules.Identity.Login.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Endpoints;

public static partial class LoginEndpoints
{
    /// <summary>The client-address limiter key of <c>providers</c>, a budget of its own inside the one login window.</summary>
    private const string ProvidersLimiterPrefix = "login-providers:";

    /// <summary>Limiter units one <c>providers</c> call spends; it makes no outbound call, so it is the cheapest route.</summary>
    private const int ProvidersCost = 1;

    /// <summary>
    /// <c>GET /v1/auth/providers</c>: the sign-in providers that have a client, so the sign-in page can offer
    /// exactly those. The answer comes from the settings revision this process last applied — no outbound call —
    /// and the names from the closed set the providers declare, so the body carries no tenant id, client id, URL
    /// or reason. Anonymous and pre-tenant like the rest of the group; throttled from the unauthenticated login
    /// budget; never cached.
    /// </summary>
    private static async Task<Result> ProvidersAsync(
        HttpContext context,
        IEnumerable<ILoginProvider> providers,
        LoginClients clients,
        ExchangeRateLimiter limiter,
        MagicLinkSecrets magicLinkSecrets,
        IOptions<LoginOptions> loginOptions,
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

        return Result.Success(new LoginProvidersResponse(
            await LoginProviderCatalog.ListedNamesAsync(providers, clients, cancellationToken).ConfigureAwait(false),
            await MagicLinkEndpoints
                .IsRequestConfiguredAsync(context.RequestServices, magicLinkSecrets, loginOptions.Value, cancellationToken)
                .ConfigureAwait(false)));
    }
}

/// <summary>The answer of <c>GET /v1/auth/providers</c>.</summary>
/// <param name="Providers">The configured sign-in providers, each one of the closed set (<c>google</c>, <c>entra</c>).</param>
/// <param name="MagicLink">Whether <c>POST /v1/auth/magic-link/request</c> would not answer 503 for configuration.</param>
internal sealed record LoginProvidersResponse(string[] Providers, bool MagicLink);
