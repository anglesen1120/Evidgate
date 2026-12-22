using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>Composition of the Linear read client.</summary>
internal static class LinearImportRegistration
{
    /// <summary>
    /// Registers <see cref="LinearImportSource"/> as a typed client on the guarded chain: redirects off, no cookies and the
    /// fixed-host allowlist, so a payload can never send the bearer token to another host.
    /// </summary>
    /// <param name="services">The calling host's collection.</param>
    internal static IHttpClientBuilder AddLinearImportClient(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Default HttpClientFactory logs request details; the Linear import sends tokens and issue text in them.
        return services.AddHttpClient<LinearImportSource>().AddGuardedTrackerHandlers().RemoveAllLoggers();
    }
}
