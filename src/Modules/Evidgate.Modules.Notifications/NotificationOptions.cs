using Evidgate.Modules.Notifications.Contracts;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Notifications;

/// <summary><c>EVIDGATE:Notifications</c>: whether this deployment sends mail, and as whom.</summary>
internal sealed class NotificationOptions
{
    public const string SectionName = "EVIDGATE:Notifications";

    /// <summary>Off by default in every environment.</summary>
    public bool EmailEnabled { get; init; }

    /// <summary>The sender, <c>address</c> or <c>Name &lt;address&gt;</c>. Required when mail is on.</summary>
    public string? From { get; init; }
}

/// <summary>Reads the switch for the features that must know it before they ask for a mail.</summary>
internal sealed class NotificationDeliverySettings(IOptions<NotificationOptions> options) : INotificationDeliverySettings
{
    public bool EmailEnabled => options.Value.EmailEnabled;
}
