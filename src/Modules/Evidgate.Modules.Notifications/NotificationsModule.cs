using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Delivery;
using Evidgate.Modules.Notifications.Email;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Notifications;

/// <summary>Registers the one outbound email channel: options, requester, send handler, retention sweep and sender.</summary>
internal static class NotificationsModule
{
    /// <summary>
    /// Composes the channel in a host. Both the Api and the Worker call this with the same configuration: the Api
    /// files requests, the Worker sends them, and the sender is registered so a development stack can capture mail.
    /// </summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configuration">The host's configuration.</param>
    /// <param name="environment">The host environment; Development alone may register the capture sender.</param>
    public static IServiceCollection AddNotificationsModule(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        services.AddOptions<NotificationOptions>()
            .Bind(configuration.GetSection(NotificationOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<NotificationOptions>>(
            new NotificationOptionsValidator(configuration, environment)));

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IPostConfigureOptions<NotificationOptions>, NotificationOptionsSecretPostConfigure>());

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<EmailSuppressions>();
        services.TryAddSingleton<ISignInLinkMailer, SignInLinkMailer>();
        services.TryAddScoped<IInviteMailAllowance, InviteMailAllowance>();
        services.TryAddSingleton<INotificationDeliverySettings, NotificationDeliverySettings>();
        services.TryAddSingleton<NotificationStore>();
        services.TryAddScoped<INotificationRequester, NotificationRequester>();

        services.AddTransactionlessTaskHandler<NotificationSendPayload, NotificationSendHandler>();
        services.AddTaskHandler<NotificationRetentionPayload, NotificationRetentionTaskHandler>();
        services.AddTaskSchedule(NotificationRetentionSweeps.Schedule);

        services.AddEmailSender(configuration, environment);
        services.AddMailProviderSettings();
        services.AddMailDiagnostic();

        return services;
    }
}
