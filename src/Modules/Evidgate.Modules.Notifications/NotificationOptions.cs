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

    /// <summary>
    /// Domains staff may publish a sender on, comma separated, matched exactly and without regard to case. Empty
    /// means no sender can be published.
    /// </summary>
    public string? AllowedSenderDomains { get; init; }

    /// <summary>The one mailbox the mail test goes to. Deployment configuration only; never in a request or log.</summary>
    public string? DiagnosticRecipient { get; init; }

    /// <summary>
    /// The provider key, named once in <c>SecretNames.ResendApiKey</c>. Never bound: the sender resolves the secret
    /// through <c>ISecretProvider</c> at each send, so the member has no public setter and the value stays out of
    /// configuration, logs and options snapshots. The member also is what the config matrix derives the key from.
    /// </summary>
    public string? ResendApiKey { get; internal set; }

    /// <summary>Set from <c>ISecretProvider</c>, never bound.</summary>
    public string? SuppressionPepper { get; internal set; }

    /// <summary>Set from <c>ISecretProvider</c>, never bound.</summary>
    public string? ResendWebhookSecret { get; internal set; }
}

/// <summary>Reads the switch for the features that must know it before they ask for a mail.</summary>
internal sealed class NotificationDeliverySettings(IOptions<NotificationOptions> options) : INotificationDeliverySettings
{
    public bool EmailEnabled => options.Value.EmailEnabled;
}
