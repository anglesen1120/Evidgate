using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Evidence.Application.Deletion;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Evidgate.Modules.Evidence.Application.StorageUsage;

/// <summary>Composition of the daily storage usage roll-up and its schedule.</summary>
internal static class EvidenceStorageUsageServiceCollectionExtensions
{
    /// <summary>
    /// Registers the roll-up, its three handlers and its schedule. Only the Worker composes it: the scan lists every
    /// tenant through the sweep role's data source and the roll-up writes metering rows, neither of which the Api holds.
    /// </summary>
    /// <param name="services">The Worker's service collection.</param>
    public static IServiceCollection AddEvidenceStorageUsage(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<StorageUsageOptions>()
            .BindConfiguration(StorageUsageOptions.SectionName)
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ITaskQueueWriter, TaskQueueWriter>();
        services.TryAddSingleton<ArtifactSweepStore>();
        services.TryAddSingleton<ArtifactTenantScan>();
        services.TryAddSingleton<StorageUsageStore>();
        services.TryAddSingleton<StorageUsageRollup>();

        services.AddTaskHandler<StorageUsageScanPayload, StorageUsageScanTaskHandler>();
        services.AddTransactionlessTaskHandler<StorageUsageOrgPayload, StorageUsageOrgTaskHandler>();
        services.AddTransactionlessTaskHandler<StorageUsageProjectPayload, StorageUsageProjectTaskHandler>();
        services.AddTaskSchedule(StorageUsageSweeps.Schedule);

        return services;
    }
}
