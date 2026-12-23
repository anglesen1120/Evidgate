using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Evidgate.Modules.Identity.Login.Oidc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Login.Google;

/// <summary>
/// The names of the two typed clients Google login uses (see <see cref="OidcHttpClients"/> for why they are separate).
/// </summary>
internal static class GoogleLoginHttpClients
{
    /// <summary>Client of the authorization-code exchange (no retry).</summary>
    internal const string TokenClient = "Evidgate.Login.Google.Token";

    /// <summary>Client of the JWKS fetch (one retry on transport failure or 5xx).</summary>
    internal const string JwksClient = "Evidgate.Login.Google.Jwks";

    /// <summary>Name of the resilience pipeline wrapped around the JWKS client.</summary>
    internal const string JwksPipeline = "google-jwks";
}

/// <summary>
/// Composition of Google federated login, following the CI authentication seam
/// (<c>IdentityModule.AddCiAuthentication</c>): options bound and validated at boot, the secret resolved
/// through a post-configurer, a typed client with a hard timeout, no redirect following and the fixed S4
/// allowlist in front of it, and the provider registered as one of the module's
/// <c>ILoginProvider</c> implementations.
/// </summary>
internal static class GoogleLoginServiceCollectionExtensions
{
    /// <summary>Registers the Google options, the typed clients, the JWKS cache and the provider.</summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configuration">The host configuration the options bind from.</param>
    internal static IServiceCollection AddGoogleLogin(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services
            .AddOptions<GoogleLoginOptions>()
            .Bind(configuration.GetSection(GoogleLoginOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<GoogleLoginOptions>, GoogleLoginOptionsValidator>());

        // The client secret is resolved through ISecretProvider after the binder (which skips
        // the internal setter) and before validation runs.
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IPostConfigureOptions<GoogleLoginOptions>, GoogleLoginOptionsSecretPostConfigure>());

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddTransient<GoogleOutboundAllowlistHandler>();

        // Registering it as <ILoginProvider, GoogleLoginProvider> makes this one call both the typed
        // client and the module's provider entry, so the federated composition's IEnumerable<ILoginProvider>
        // resolves it without a second descriptor (which TryAddEnumerable would reject for a factory).
        services
            .AddHttpClient<ILoginProvider, GoogleLoginProvider>(GoogleLoginHttpClients.TokenClient)
            .ConfigureGoogleTokenExchange();

        services.AddJwksClient<GoogleOutboundAllowlistHandler>(
            GoogleLoginHttpClients.JwksClient,
            GoogleLoginHttpClients.JwksPipeline,
            provider => provider.GetRequiredService<IOptions<GoogleLoginOptions>>().Value.HttpTimeoutSeconds);

        // A singleton: the cache owns the in-flight fetch, and one instance is one single flight.
        services.TryAddSingleton<IGoogleJwksProvider>(provider => new HttpGoogleJwksCache(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(GoogleLoginHttpClients.JwksClient),
            provider.GetRequiredService<IOptions<GoogleLoginOptions>>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<HttpGoogleJwksCache>>()));

        services.TryAddSingleton<GoogleIdTokenValidator>();

        return services;
    }

    /// <summary>The guards of every client that posts an authorization code to Google, customer or staff.</summary>
    internal static IHttpClientBuilder ConfigureGoogleTokenExchange(this IHttpClientBuilder builder)
    {
        builder.Services.TryAddTransient<GoogleOutboundAllowlistHandler>();

        return builder.ConfigureTokenExchange<GoogleOutboundAllowlistHandler>(
            provider => provider.GetRequiredService<IOptions<GoogleLoginOptions>>().Value.HttpTimeoutSeconds);
    }
}
