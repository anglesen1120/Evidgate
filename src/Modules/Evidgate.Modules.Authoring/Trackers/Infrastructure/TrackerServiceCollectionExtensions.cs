using Evidgate.BuildingBlocks.Observability.Redaction;
using Evidgate.Modules.Authoring.Trackers.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>Composition of the tracker connections: options, the guarded provider client, the callback and the store.</summary>
internal static class TrackerServiceCollectionExtensions
{
    /// <summary>
    /// The HttpClient timeout covers the response headers only; <see cref="TrackerProviderClient.Deadline"/> bounds the
    /// body as well. Redirects are off and every host is checked by <see cref="TrackerOutboundAllowlistHandler"/>.
    /// </summary>
    private static readonly TimeSpan ProviderTimeout = TrackerProviderClient.Deadline;

    /// <summary>
    /// Registers the tracker connections. A provider with no client id or secret stays unavailable (its connect route
    /// answers 409); a malformed redirect URI stops the host at start.
    /// </summary>
    /// <param name="services">The calling host's collection.</param>
    public static IServiceCollection AddTrackerConnections(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<JiraCloudTrackerOptions>().BindConfiguration(JiraCloudTrackerOptions.SectionName).ValidateOnStart();
        services.AddOptions<LinearTrackerOptions>().BindConfiguration(LinearTrackerOptions.SectionName).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<JiraCloudTrackerOptions>, TrackerOAuthOptionsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<LinearTrackerOptions>, TrackerOAuthOptionsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<JiraCloudTrackerOptions>, TrackerOAuthOptionsSecretPostConfigure>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<LinearTrackerOptions>, TrackerOAuthOptionsSecretPostConfigure>());

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddTransient<TrackerOutboundAllowlistHandler>();
        services.AddHttpClient<ITrackerProviderClient, TrackerProviderClient>(client => client.Timeout = ProviderTimeout)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            })
            .AddHttpMessageHandler<TrackerOutboundAllowlistHandler>()
            // Tokens and provider URLs pass through this client; the default logger would record them.
            .RemoveAllLoggers();

        services.TryAddScoped<TrackerCallbackService>();
        services.TryAddSingleton<ITrackerTokenStore>(provider =>
            (ITrackerTokenStore)provider.GetRequiredService<ITrackerConnectionStore>());
        services.TryAddSingleton<ITrackerWriteStore>(provider =>
            (ITrackerWriteStore)provider.GetRequiredService<ITrackerConnectionStore>());
        services.TryAddScoped<ITrackerTokenSource, TrackerTokenSource>();
        services.TryAddScoped<TrackerImportRunner>();
        services.TryAddScoped<TrackerImportPageUnit>();

        // The read-side sources share the guarded handler chain (no redirects, fixed hosts) of the connection client.
        services.AddJiraImportClient();
        services.AddLinearImportClient();
        services.AddTransient<ITrackerImportSource>(provider => provider.GetRequiredService<JiraImportSource>());
        services.AddTransient<ITrackerImportSource>(provider => provider.GetRequiredService<LinearImportSource>());
        // Issue writes: the same guarded chain, and no default logger, which would record the request URL.
        services.AddHttpClient<JiraIssueWriter>().AddGuardedTrackerHandlers().RemoveAllLoggers();
        services.AddHttpClient<LinearIssueWriter>().AddGuardedTrackerHandlers().RemoveAllLoggers();
        services.AddTransient<ITrackerIssueWriter>(provider => provider.GetRequiredService<JiraIssueWriter>());
        services.AddTransient<ITrackerIssueWriter>(provider => provider.GetRequiredService<LinearIssueWriter>());
        services.AddOptions<TrackerIssueLinkOptions>().BindConfiguration(TrackerIssueLinkOptions.SectionName);
        services.TryAddSingleton<SecretRedactor>();
        services.TryAddSingleton<TrackerIssueContent>();
        services.TryAddScoped<TrackerFilingPlanner>();
        services.TryAddScoped<TrackerFilingService>();
        services.TryAddScoped<TrackerImportPageWriter>();
        services.TryAddScoped<TrackerImportService>();

        return services.AddTrackerPersistence();
    }
}
