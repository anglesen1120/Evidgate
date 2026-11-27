using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>Composition of the Jira import client.</summary>
internal static class JiraImportRegistration
{
    /// <summary>
    /// Registers <see cref="JiraImportSource"/> as a typed client behind the same guarded chain as the OAuth client:
    /// redirects off, no cookies, fixed provider hosts only.
    /// </summary>
    /// <param name="services">The calling host's collection.</param>
    internal static IHttpClientBuilder AddJiraImportClient(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services.AddHttpClient<JiraImportSource>().AddGuardedTrackerHandlers();
    }
}
