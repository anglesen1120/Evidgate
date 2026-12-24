using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>
/// The outbound email channel's counters, kept in their own file: sends by closed template and outcome vocabulary,
/// and dead-letters without labels. No tenant, notification id, address or domain in any label.
/// </summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Counter of notification outcomes, by template and result.</summary>
    public const string NotificationSentMetricName = "evidgate_notification_sent_total";

    /// <summary>Counter of notifications that ended dead-lettered.</summary>
    public const string NotificationDeadLetterMetricName = "evidgate_notification_dead_letter_total";

    private static readonly HashSet<string> NotificationTemplateLabels = new(StringComparer.Ordinal)
    {
        "invite",
        "support_grant",
        "support_grant_requested",
        "support_grant_expired",
        "quota_warning",
    };

    private static readonly HashSet<string> NotificationResultLabels = new(StringComparer.Ordinal)
    {
        "sent",
        "failed",
        "expired",
        "dead_letter",
        "suppressed",
    };

    private static readonly Counter<long> NotificationSent = EvidgateMeter.Instance.CreateCounter<long>(
        NotificationSentMetricName,
        unit: "{notification}",
        description: "Notifications that reached a terminal outcome, counted once after the transaction commits, by closed template (invite, support_grant, support_grant_requested, support_grant_expired, quota_warning) and result (sent, failed, expired, dead_letter, suppressed). Never an address, a domain or an id.");

    private static readonly Counter<long> NotificationDeadLetter = EvidgateMeter.Instance.CreateCounter<long>(
        NotificationDeadLetterMetricName,
        unit: "{notification}",
        description: "Notifications that ended dead-lettered, counted once after the transaction commits. Carries no label.");

    /// <summary>
    /// Counts one terminal notification outcome. Unknown template or result values collapse to <c>other</c>, so a
    /// bad call site can neither throw nor widen the label vocabulary.
    /// </summary>
    /// <param name="template">A stored template key, such as <c>invite</c> or <c>quota_warning</c>.</param>
    /// <param name="result">One of <c>sent</c>, <c>failed</c>, <c>expired</c> or <c>dead_letter</c>.</param>
    public static void RecordNotificationSent(string template, string result) =>
        NotificationSent.Add(
            1,
            new KeyValuePair<string, object?>("template", NotificationTemplateLabels.Contains(template) ? template : "other"),
            new KeyValuePair<string, object?>("result", NotificationResultLabels.Contains(result) ? result : "other"));

    /// <summary>Counts one notification that ended dead-lettered, after the transition committed.</summary>
    public static void RecordNotificationDeadLetter() => NotificationDeadLetter.Add(1);
}
