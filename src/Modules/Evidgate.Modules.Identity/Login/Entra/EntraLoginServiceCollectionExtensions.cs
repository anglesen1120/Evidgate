using Evidgate.Modules.Identity.Login.Oidc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Login.Entra;

/// <summary>The names of the two typed clients Entra login uses (see <see cref="OidcHttpClients"/> for why they are separate).</summary>
internal static class EntraLoginHttpClients
{
    /// <summary>Client of the authorization-code exchange (no retry).</summary>
    internal const string TokenClient = "Evidgate.Login.Entra.Token";

    /// <summary>Client of the JWKS fetch (one retry on transport failure or 5xx).</summary>
    internal const string JwksClient = "Evidgate.Login.Entra.Jwks";

    /// <summary>Name of the resilience pipeline wrapped around the JWKS client.</summary>
    internal const string JwksPipeline = "entra-jwks";
}

/// <summary>Composition of Microsoft Entra ID sign-in, shaped like Google's: options validated at boot, the secret through a post-configurer, guarded typed clients.</summary>
internal static class EntraLoginServiceCollectionExtensions
{
    /// <summary>Registers the Entra options, the typed clients, the JWKS cache and the provider.</summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configuration">The host configuration the options bind from.</param>
    internal static IServiceCollection AddEntraLogin(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services
            .AddOptions<EntraLoginOptions>()
            .Bind(configuration.GetSection(EntraLoginOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<EntraLoginOptions>, EntraLoginOptionsValidator>());
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IPostConfigureOptions<EntraLoginOptions>, EntraLoginOptionsSecretPostConfigure>());

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddTransient<EntraOutboundAllowlistHandler>();

        // The provider is the typed client of its own concrete type (the factory allows one typed client
        // per type, and Google already owns ILoginProvider), then listed as an ILoginProvider.
        services
            .AddHttpClient<EntraLoginProvider>(EntraLoginHttpClients.TokenClient)
            .ConfigureTokenExchange<EntraOutboundAllowlistHandler>(
                provider => provider.GetRequiredService<IOptions<EntraLoginOptions>>().Value.HttpTimeoutSeconds);
        services.AddTransient<ILoginProvider>(provider => provider.GetRequiredService<EntraLoginProvider>());

        services.AddJwksClient<EntraOutboundAllowlistHandler>(
            EntraLoginHttpClients.JwksClient,
            EntraLoginHttpClients.JwksPipeline,
            provider => provider.GetRequiredService<IOptions<EntraLoginOptions>>().Value.HttpTimeoutSeconds);

        // A singleton: the cache owns the in-flight fetch, and one instance is one single flight.
        services.TryAddSingleton<IEntraJwksProvider>(provider => new HttpEntraJwksCache(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(EntraLoginHttpClients.JwksClient),
            provider.GetRequiredService<IOptions<EntraLoginOptions>>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<HttpEntraJwksCache>>()));

        services.TryAddSingleton<EntraIdTokenValidator>();

        return services;
    }
}
