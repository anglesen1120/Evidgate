using Evidgate.BuildingBlocks.Persistence.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>Composition of the script stability sweep: only the Worker composes it; the Api never runs the sweep.</summary>
internal static class ScriptStabilitySweepRegistration
{
    /// <summary>Registers the sweep's due store, its task handler and its hourly schedule.</summary>
    /// <param name="services">The host's service collection.</param>
    public static IServiceCollection AddAuthoringScriptStabilitySweep(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ScriptStabilitySweepStore>();
        services.AddTaskHandler<ScriptStabilitySweepPayload, ScriptStabilitySweepTaskHandler>();
        services.AddTaskSchedule(ScriptStabilitySweep.Schedule);

        return services;
    }
}
