using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Authoring.Trackers.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>Composition of the tracker sync: the claim and status store (both hosts), and the jobs the Worker runs.</summary>
internal static class TrackerJobsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the sync claim and status store. The routes and the sweep both resolve it against the open tenant
    /// scope, so it is a singleton like the connection store and the Api composes it with the module.
    /// </summary>
    /// <param name="services">The host's service collection.</param>
    public static IServiceCollection AddTrackerSyncRequests(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ITrackerSyncRequestStore, TrackerSyncRequestStore>();
        return services;
    }

    /// <summary>
    /// Registers the sync run handler and its job, the daily sweep handler and its five-minute schedule, and routes
    /// the run task to its own queue. Only the Worker composes it; the Api composes only the read side and the
    /// routes through <c>AddAuthoringModule</c>.
    /// </summary>
    /// <param name="services">The host's service collection.</param>
    public static IServiceCollection AddAuthoringTrackerJobs(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddTrackerSyncRequests();
        services.TryAddScoped<TrackerSyncRunStore>();
        services.TryAddScoped<TrackerSyncJob>();
        services.AddTransactionlessTaskHandler<TrackerSyncPayload, TrackerSyncTaskHandler>();

        services.TryAddSingleton<TrackerSyncSweepStore>();
        services.AddTaskHandler<TrackerSyncSweepPayload, TrackerSyncSweepTaskHandler>();
        services.AddTaskSchedule(TrackerSyncSweep.Schedule);

        // A run may take minutes; unless the deployment routed the type itself, it goes to its own queue, which the
        // worker consumes from the route targets at the default concurrency.
        services.AddOptions<TasksOptions>().PostConfigure(options =>
        {
            if (options.QueueRoutes.All(route => !string.Equals(route.TaskType, TrackerSyncTasks.RunType, StringComparison.Ordinal)))
            {
                options.QueueRoutes.Add(new QueueRouteOptions { TaskType = TrackerSyncTasks.RunType, Queue = TrackerSyncTasks.RunQueue });
            }
        });

        return services;
    }
}
