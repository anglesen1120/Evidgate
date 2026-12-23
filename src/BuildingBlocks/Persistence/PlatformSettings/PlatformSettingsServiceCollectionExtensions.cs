using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Evidgate.BuildingBlocks.Persistence.PlatformSettings;

/// <summary>Registration of the live platform settings.</summary>
public static class PlatformSettingsServiceCollectionExtensions
{
    /// <summary>Registers the reader and the refresh loop; a host with no registered group does nothing with them.</summary>
    public static IServiceCollection AddPlatformSettings(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<PlatformSettingsRefreshOptions>();
        services.TryAddSingleton<PlatformSettingsReader>();
        services.TryAddSingleton<IPlatformSettings>(provider => provider.GetRequiredService<PlatformSettingsReader>());
        services.AddHostedService<PlatformSettingsRefresher>();
        return services;
    }

    /// <summary>Registers one settings group. The group's name is unique across the host.</summary>
    public static IServiceCollection AddPlatformSettingsGroup(
        this IServiceCollection services, Func<IServiceProvider, PlatformSettingsGroup> group)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(group);

        services.AddSingleton(group);
        return services;
    }
}
