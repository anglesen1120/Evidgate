using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.Modules.Identity.Login.Entra;
using Evidgate.Modules.Identity.Login.Google;
using Evidgate.Modules.Identity.Login.Oidc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Login.Settings;

/// <summary>
/// The two platform settings groups of customer sign-in, one per provider: the client id and its write-only
/// secret. Issuer, endpoints and tenant rules stay deployment configuration and are not settable here.
/// </summary>
internal static class SignInSettings
{
    internal const string GoogleGroup = "signin.google";
    internal const string EntraGroup = "signin.entra";
    internal const string ClientId = "client_id";
    internal const string ClientSecret = "client_secret";

    internal static PlatformSettingsGroup Google(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<GoogleLoginOptions>>().Value;

        return Declare(
            GoogleGroup,
            GoogleLoginOptions.SectionName + ":ClientId",
            options.ClientId,
            () => LoginClient.FromDeployment(options.ClientId, options.ClientSecret) is not null,
            () => new SignInEndpoint(
                GoogleLoginProvider.ProviderName,
                GoogleLoginHttpClients.TokenClient,
                options.TokenEndpoint,
                options.HttpTimeoutSeconds,
                options.MaxResponseBytes),
            services);
    }

    internal static PlatformSettingsGroup Entra(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<EntraLoginOptions>>().Value;

        return Declare(
            EntraGroup,
            EntraLoginOptions.SectionName + ":ClientId",
            options.ClientId,
            () => LoginClient.FromDeployment(options.ClientId, options.ClientSecret) is not null,
            () => new SignInEndpoint(
                EntraLoginProvider.ProviderName,
                EntraLoginHttpClients.TokenClient,
                options.TokenEndpoint,
                options.HttpTimeoutSeconds,
                options.MaxResponseBytes),
            services);
    }

    private static PlatformSettingsGroup Declare(
        string group,
        string clientIdKey,
        string? configuredClientId,
        Func<bool> deployed,
        Func<SignInEndpoint> endpoint,
        IServiceProvider services) =>
        new(
            group,
            schemaVersion: 1,
            fields:
            [
                new PlatformSettingField(
                    ClientId, PlatformSettingKind.Text, clientIdKey, MaxLength: OidcOptionsChecks.MaxClientIdLength),
            ],
            baseline: new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [ClientId] = configuredClientId ?? string.Empty,
            },
            secretSlots:
            [
                new PlatformSecretSlot(ClientSecret, RefusesBlank: true, Deployed: _ => ValueTask.FromResult(deployed())),
            ],
            // Resolved at publish time: the check reads settings, whose reader is built from these declarations.
            check: (candidate, cancellationToken) => services
                .GetRequiredService<SignInSettingsCheck>()
                .CheckAsync(group, endpoint(), candidate, cancellationToken),
            awaitsSecret: true);
}

/// <summary>Where a provider's client pair is proven.</summary>
/// <param name="Provider">The provider's route value, which names the registered callback.</param>
/// <param name="HttpClientName">The provider's guarded token-exchange client.</param>
/// <param name="TokenEndpoint">The token endpoint.</param>
/// <param name="HttpTimeoutSeconds">One deadline for the whole check.</param>
/// <param name="MaxResponseBytes">Largest response body read.</param>
internal sealed record SignInEndpoint(
    string Provider, string HttpClientName, string TokenEndpoint, int HttpTimeoutSeconds, int MaxResponseBytes);
