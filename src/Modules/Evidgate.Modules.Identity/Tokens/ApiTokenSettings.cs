using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.Modules.Identity.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Tokens;

/// <summary>The API token values platform staff can change live.</summary>
internal static class ApiTokenSettings
{
    /// <summary>The settings group.</summary>
    public const string Group = "identity.api_token";

    /// <summary>The longest lifetime a new token may ask for; existing tokens keep the expiry they were given.</summary>
    public const string MaxLifetimeDays = "max_lifetime_days";

    /// <summary>The ceiling a published value cannot pass; the same number as the option's range.</summary>
    public const int LifetimeCeilingDays = 3650;

    /// <summary>The group as this host declares it, with the configured value as its baseline.</summary>
    public static PlatformSettingsGroup Declare(IServiceProvider services) => new(
        Group,
        schemaVersion: 1,
        [
            new PlatformSettingField(
                MaxLifetimeDays,
                PlatformSettingKind.WholeNumber,
                $"{ApiTokenOptions.SectionName}:{nameof(ApiTokenOptions.MaxLifetimeDays)}",
                Minimum: 1,
                Maximum: LifetimeCeilingDays),
        ],
        new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [MaxLifetimeDays] = services.GetRequiredService<IOptions<ApiTokenOptions>>().Value.MaxLifetimeDays,
        });
}
