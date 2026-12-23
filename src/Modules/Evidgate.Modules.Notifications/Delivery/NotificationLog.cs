using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Notifications.Delivery;

/// <summary>
/// The channel's log lines: notification id, template, org id, recipient domain and fixed codes only. Never a
/// recipient address, a rendered body, an invite token or a link.
/// </summary>
internal static partial class NotificationLog
{
    [LoggerMessage(
        EventId = 2800,
        Level = LogLevel.Information,
        Message = "Notification {NotificationId} for template {Template} in organization {OrgId} sent to {RecipientDomain}")]
    public static partial void Sent(
        ILogger logger,
        Guid notificationId,
        string template,
        Guid orgId,
        string recipientDomain);

    [LoggerMessage(
        EventId = 2801,
        Level = LogLevel.Warning,
        Message = "Notification {NotificationId} for template {Template} in organization {OrgId} failed for {RecipientDomain} with {Code}")]
    public static partial void Failed(
        ILogger logger,
        Guid notificationId,
        string template,
        Guid orgId,
        string recipientDomain,
        string code);

    [LoggerMessage(
        EventId = 2803,
        Level = LogLevel.Warning,
        Message = "Notification {NotificationId} for template {Template} in organization {OrgId} dead-lettered for {RecipientDomain} with {Code} after {Attempts} attempts")]
    public static partial void DeadLettered(
        ILogger logger,
        Guid notificationId,
        string template,
        Guid orgId,
        string recipientDomain,
        string code,
        long attempts);

    [LoggerMessage(
        EventId = 2804,
        Level = LogLevel.Debug,
        Message = "Notification {NotificationId} for template {Template} in organization {OrgId} deferred while mail is off or the suppression pepper is missing")]
    public static partial void Deferred(
        ILogger logger,
        Guid notificationId,
        string template,
        Guid orgId);

    [LoggerMessage(
        EventId = 2805,
        Level = LogLevel.Debug,
        Message = "Notification {NotificationId} in organization {OrgId} skipped in state {State}")]
    public static partial void Skipped(ILogger logger, Guid notificationId, Guid orgId, string state);

    [LoggerMessage(
        EventId = 2806,
        Level = LogLevel.Information,
        Message = "Notification {NotificationId} for template {Template} in organization {OrgId} suppressed with {Code}")]
    public static partial void Suppressed(
        ILogger logger,
        Guid notificationId,
        string template,
        Guid orgId,
        string code);

    [LoggerMessage(
        EventId = 2809,
        Level = LogLevel.Information,
        Message = "Notification retention touched {Touched} rows (batch limit {Limit})")]
    public static partial void Retention(ILogger logger, int touched, int limit);
}
