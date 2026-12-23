using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace Evidgate.Modules.Identity.Login.Oidc;

/// <summary>
/// The outbound HTTP guards every OIDC login provider shares: two typed clients on purpose — the token POST
/// carries a single-use authorization code and must never be retried, while the JWKS GET is idempotent and
/// carries the one bounded retry — each with no redirect following and the provider's own allow-list handler
/// in front of the primary handler.
/// </summary>
internal static class OidcHttpClients
{
    /// <summary>Budget of one JWKS attempt: the per-attempt timeout the pipeline applies inside the retry.</summary>
    /// <param name="httpTimeoutSeconds">The provider's configured hard timeout of one call.</param>
    internal static TimeSpan JwksAttemptTimeout(int httpTimeoutSeconds) => TimeSpan.FromSeconds(httpTimeoutSeconds);

    /// <summary>
    /// Budget of one whole JWKS fetch: two attempts plus the retry delay and a little slack. The client's
    /// own <c>Timeout</c> is infinite, so this — not a shorter client timeout — is what bounds the call.
    /// </summary>
    /// <param name="httpTimeoutSeconds">The provider's configured hard timeout of one call.</param>
    internal static TimeSpan JwksTotalTimeout(int httpTimeoutSeconds) =>
        (JwksAttemptTimeout(httpTimeoutSeconds) * 2) + TimeSpan.FromSeconds(2);

    /// <summary>
    /// The guards of a client that posts an authorization code: hard timeout, no redirect, allow-list only.
    /// No resilience handler — the code is single-use, so a retry would always fail and would burn the code.
    /// </summary>
    /// <typeparam name="THandler">The provider's allow-list handler.</typeparam>
    /// <param name="builder">The typed client's builder.</param>
    /// <param name="httpTimeoutSeconds">Reads the provider's configured hard timeout once the container exists.</param>
    internal static IHttpClientBuilder ConfigureTokenExchange<THandler>(
        this IHttpClientBuilder builder,
        Func<IServiceProvider, int> httpTimeoutSeconds)
        where THandler : DelegatingHandler
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(httpTimeoutSeconds);

        return builder
            .ConfigureHttpClient((provider, client) => client.Timeout = TimeSpan.FromSeconds(httpTimeoutSeconds(provider)))
            .ConfigurePrimaryHttpMessageHandler(PrimaryHandler)
            .AddHttpMessageHandler<THandler>();
    }

    /// <summary>
    /// The JWKS client: the same guards plus one bounded retry. Its time budget lives in the pipeline, so the
    /// client timeout is infinite: a shorter client timeout would abort the whole pipeline (including the
    /// retry) before the per-attempt timeout inside it could ever fire.
    /// </summary>
    /// <typeparam name="THandler">The provider's allow-list handler.</typeparam>
    /// <param name="services">The host's collection.</param>
    /// <param name="clientName">The named client.</param>
    /// <param name="pipelineName">The resilience pipeline name.</param>
    /// <param name="httpTimeoutSeconds">Reads the provider's configured hard timeout once the container exists.</param>
    internal static void AddJwksClient<THandler>(
        this IServiceCollection services,
        string clientName,
        string pipelineName,
        Func<IServiceProvider, int> httpTimeoutSeconds)
        where THandler : DelegatingHandler
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(httpTimeoutSeconds);

        services
            .AddHttpClient(clientName, (_, client) => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(PrimaryHandler)
            .AddHttpMessageHandler<THandler>()
            .AddResilienceHandler(pipelineName, (builder, context) =>
            {
                var seconds = httpTimeoutSeconds(context.ServiceProvider);

                // Order is outermost first: the total budget wraps the retry, and the per-attempt timeout
                // sits inside it, so a slow attempt is retried once instead of cancelling the operation.
                builder.AddTimeout(JwksTotalTimeout(seconds));

                // At most one retry, on the failures the strategy already classifies as transient
                // (HttpRequestException, TimeoutRejectedException, 5xx and 408): a JWKS GET is idempotent.
                builder.AddRetry(new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = 1,
                    Delay = TimeSpan.FromMilliseconds(200),
                    BackoffType = DelayBackoffType.Constant,
                });

                builder.AddTimeout(JwksAttemptTimeout(seconds));
            });
    }

    // A redirect would leave the allowlisted host; the client lives long, so it must still follow DNS.
    private static SocketsHttpHandler PrimaryHandler() => new()
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };
}
