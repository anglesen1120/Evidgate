using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Notifications.Email;

/// <summary>
/// The platform settings group that decides which provider, sender and key outbound mail uses. Staff choose the
/// sender and write the key; the provider, its host and every path stay fixed in code, so no caller supplies an
/// address to call.
/// </summary>
internal static class MailProviderSettings
{
    internal const string Group = "mail.provider";
    internal const string ProviderField = "provider";
    internal const string SenderField = "sender";
    internal const string ApiKeySlot = "api_key";

    /// <summary>The only provider this build can send through.</summary>
    internal const string Resend = "resend";

    // Longest a key a staff member may paste; Resend keys are about forty characters.
    private const int MaxKeyLength = 512;

    /// <summary>
    /// Registers the group, the check that proves a candidate pair against the provider, the client that check
    /// calls through, and the resolver the senders use.
    /// </summary>
    internal static IServiceCollection AddMailProviderSettings(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddPlatformSettingsGroup(Declare);
        services.TryAddSingleton<DeploymentMailSenderResolver>();
        services.TryAddSingleton<IMailSenderResolver, PlatformMailSenderResolver>();
        services.TryAddSingleton<ResendDomainProbe>();
        services.TryAddSingleton<MailProviderCheck>();
        services
            .AddHttpClient(ResendDomainProbe.HttpClientName, static client => client.Timeout = ResendDomainProbe.Timeout)
            .ConfigurePrimaryHttpMessageHandler(static () => EmailSenderRegistration.CreateHandler())
            .RemoveAllLoggers();
        return services;
    }

    private static PlatformSettingsGroup Declare(IServiceProvider services)
    {
        var configured = services.GetRequiredService<IOptions<NotificationOptions>>().Value.From?.Trim();
        var secrets = services.GetRequiredService<ISecretProvider>();
        return new PlatformSettingsGroup(
            Group,
            schemaVersion: 1,
            fields:
            [
                new PlatformSettingField(
                    ProviderField, PlatformSettingKind.Text, ConfigurationKey: Group + "." + ProviderField, MaxLength: 32),
                new PlatformSettingField(
                    SenderField,
                    PlatformSettingKind.Text,
                    ConfigurationKey: NotificationOptions.SectionName + ":From",
                    MaxLength: NotificationValidation.MaxSenderLength),
            ],
            baseline: new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [ProviderField] = Resend,
                // A configured sender this build would refuse is not shown as the baseline.
                [SenderField] = NotificationValidation.IsValidSender(configured) ? configured! : string.Empty,
            },
            secretSlots:
            [
                new PlatformSecretSlot(
                    ApiKeySlot,
                    MaxLength: MaxKeyLength,
                    RefusesBlank: true,
                    Deployed: async cancellationToken => await secrets
                        .GetSecretAsync(SecretNames.ResendApiKey, cancellationToken)
                        .ConfigureAwait(false) is not null),
            ],
            // Resolved at publish time: the check reads settings, whose reader is built from these declarations.
            check: (candidate, cancellationToken) => services
                .GetRequiredService<MailProviderCheck>()
                .CheckAsync(candidate, cancellationToken),
            awaitsSecret: true,
            requiresRecentSignIn: true);
    }
}
