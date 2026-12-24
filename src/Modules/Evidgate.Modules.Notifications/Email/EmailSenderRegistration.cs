using Evidgate.BuildingBlocks.Persistence.Secrets;
using Evidgate.Modules.Notifications.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Evidgate.Modules.Notifications.Email;

/// <summary>Chooses the one outbound mail sender a host has: Resend, or the development capture sender.</summary>
internal static class EmailSenderRegistration
{
    /// <summary>
    /// Registers <see cref="ResendEmailSender"/> behind a client that follows no redirect, keeps no cookie and removes
    /// the factory's request logger; in Development it registers only <see cref="CaptureEmailSender"/> instead.
    /// </summary>
    internal static IServiceCollection AddEmailSender(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        services.AddOptions<NotificationOptions>().Bind(configuration.GetSection(NotificationOptions.SectionName));
        services.AddEvidgateSecrets(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddLogging();

        if (environment.IsDevelopment())
        {
            services.TryAddSingleton<CaptureEmailSender>();
            services.AddSingleton<IEmailSender>(static provider => provider.GetRequiredService<CaptureEmailSender>());
            return services;
        }

        services
            .AddHttpClient<ResendEmailSender>(static client => client.Timeout = ResendEmailSender.RequestTimeout)
            .ConfigurePrimaryHttpMessageHandler(static () => CreateHandler())
            .RemoveAllLoggers();
        services.AddTransient<IEmailSender>(static provider => provider.GetRequiredService<ResendEmailSender>());
        return services;
    }

    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = ResendEmailSender.RequestTimeout,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ActivityHeadersPropagator = null,
        MaxResponseDrainSize = 0,
    };
}
