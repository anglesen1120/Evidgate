using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Evidgate.Modules.Evidence.Application.Deletion;

/// <summary>Composition of the retention job and the orphan sweeper.</summary>
internal static class ArtifactSweepServiceCollectionExtensions
{
    /// <summary>
    /// Registers both jobs, their schedules and their options. Only the Worker composes it: the jobs hold the sweep
    /// role's connection and the right to delete and list objects, which the Api must not.
    /// </summary>
    /// <param name="services">The Worker's service collection.</param>
    public static IServiceCollection AddEvidenceArtifactSweeps(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<RetentionJobOptions>()
            .BindConfiguration(RetentionJobOptions.SectionName)
            .ValidateOnStart();
        services.AddOptions<OrphanSweepOptions>()
            .BindConfiguration(OrphanSweepOptions.SectionName)
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ITaskQueueWriter, TaskQueueWriter>();
        services.TryAddSingleton<ArtifactSweepStore>();
        services.TryAddSingleton<ArtifactStoreCanary>();
        services.TryAddSingleton<ArtifactDeletion>();
        services.TryAddSingleton<OrphanSweepPage>();
        services.TryAddSingleton<ArtifactTenantScan>();

        services.AddTaskHandler<ArtifactRetentionScanPayload, ArtifactRetentionScanTaskHandler>();
        services.AddTaskHandler<OrphanSweepScanPayload, OrphanSweepScanTaskHandler>();
        services.AddTransactionlessTaskHandler<ArtifactRetentionPayload, ArtifactRetentionTaskHandler>();
        services.AddTransactionlessTaskHandler<OrphanSweepPayload, OrphanSweepTaskHandler>();
        services.AddTaskSchedule(ArtifactSweeps.RetentionSchedule);
        services.AddTaskSchedule(ArtifactSweeps.OrphanSchedule);

        return services;
    }
}
