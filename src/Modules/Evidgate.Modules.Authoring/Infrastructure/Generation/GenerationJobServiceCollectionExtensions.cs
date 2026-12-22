using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application.Generation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

/// <summary>Registers the generation run handler, its job, its store and the shared time source.</summary>
internal static class GenerationJobServiceCollectionExtensions
{
    /// <summary>
    /// Registers the run task handler and its scoped job. The handler opens its own tenant scopes per attempt and
    /// resolves the scoped job inside each scope, so only the Worker composes this extension.
    /// </summary>
    /// <param name="services">The host's service collection.</param>
    internal static IServiceCollection AddAuthoringGenerationJobs(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ITenantDb, TenantDb>();
        services.TryAddScoped<GenerationRunStore>();
        services.TryAddScoped<GenerationRunJob>();
        services.AddTransactionlessTaskHandler<GenerationRunPayload, GenerationRunTaskHandler>();

        return services;
    }
}
