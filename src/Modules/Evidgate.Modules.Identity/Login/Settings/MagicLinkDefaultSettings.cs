using Evidgate.BuildingBlocks.Persistence.PlatformSettings;

namespace Evidgate.Modules.Identity.Login.Settings;

/// <summary>
/// The platform setting that decides whether an organization created from now on has e-mail sign-in switched on.
/// Each organization takes a copy of it when it is created and keeps its own value afterwards, so publishing a new
/// default never changes an existing organization.
/// </summary>
internal static class MagicLinkDefaultSettings
{
    /// <summary>The settings group.</summary>
    internal const string Group = "signin.magic_link";

    /// <summary>Whether a new organization starts with e-mail sign-in on.</summary>
    internal const string DefaultEnabled = "default_enabled";

    /// <summary>
    /// The group as this host declares it. The baseline is a constant (on, as before the setting existed), not a
    /// deployment key, so the first revision always matches it and no configuration drift can arise.
    /// </summary>
    internal static PlatformSettingsGroup Declare(IServiceProvider services) => new(
        Group,
        schemaVersion: 1,
        fields:
        [
            new PlatformSettingField(DefaultEnabled, PlatformSettingKind.Boolean, ConfigurationKey: Group + "." + DefaultEnabled),
        ],
        baseline: new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [DefaultEnabled] = true,
        },
        requiresRecentSignIn: true);
}
