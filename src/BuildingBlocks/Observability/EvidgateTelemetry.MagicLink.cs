using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>The e-mail sign-in link instruments, kept apart so each telemetry file stays under the size limit.</summary>
public static partial class EvidgateTelemetry
{
    /// <summary>
    /// Counter of link requests by outcome: <c>accepted</c> (every answer of 202, whatever the address was),
    /// <c>throttled_ip</c> (429 from the client-address budget) or <c>invalid</c> (a body or address that is refused).
    /// The address itself is never a label, and nothing here tells a known address from an unknown one.
    /// </summary>
    public const string MagicLinkRequestMetricName = "evidgate_magic_link_requests_total";

    /// <summary>
    /// Counter of link verifications by outcome: <c>ok</c>, <c>wrong_browser</c>, <c>gone</c> (unknown, expired,
    /// replayed or killed), <c>no_membership</c> or <c>disabled</c>.
    /// </summary>
    public const string MagicLinkVerifyMetricName = "evidgate_magic_link_verifications_total";

    /// <summary>Counter of requests whose address belongs to more than one account (no link was issued). No labels.</summary>
    public const string MagicLinkAmbiguousMetricName = "evidgate_magic_link_ambiguous_total";

    /// <summary>
    /// Counter of sign-in link mails by result: <c>sent</c>, <c>failed</c> (the provider refused or the send
    /// threw or timed out), <c>dropped</c> (the queue was full or shutdown cut it off) or <c>suppressed</c> (the
    /// address is on the suppression list and no provider call was made). Never labelled with an address or link.
    /// </summary>
    public const string MagicLinkMailMetricName = "evidgate_magic_link_mail_total";

    private static readonly Counter<long> MagicLinkRequests = EvidgateMeter.Instance.CreateCounter<long>(
        MagicLinkRequestMetricName,
        unit: "{request}",
        description: "E-mail sign-in link requests by outcome (accepted, throttled_ip, invalid). Never labelled with an address, a token or a client address.");

    private static readonly Counter<long> MagicLinkVerifications = EvidgateMeter.Instance.CreateCounter<long>(
        MagicLinkVerifyMetricName,
        unit: "{request}",
        description: "E-mail sign-in link verifications by outcome (ok, wrong_browser, gone, no_membership, disabled). Never labelled with a token, a cookie or an id.");

    private static readonly Counter<long> MagicLinkAmbiguousAddresses = EvidgateMeter.Instance.CreateCounter<long>(
        MagicLinkAmbiguousMetricName,
        unit: "{request}",
        description: "E-mail sign-in link requests for an address shared by more than one account; no link is sent for them. No labels.");

    private static readonly Counter<long> MagicLinkMails = EvidgateMeter.Instance.CreateCounter<long>(
        MagicLinkMailMetricName,
        unit: "{mail}",
        description: "Sign-in link mails by result (sent, failed, dropped, suppressed). Never labelled with an address, a token or a link.");

    /// <summary>Counts one link request under the closed vocabulary of <see cref="MagicLinkRequestMetricName"/>.</summary>
    /// <param name="outcome">One of <c>accepted</c>, <c>throttled_ip</c>, <c>invalid</c>.</param>
    public static void RecordMagicLinkRequest(string outcome) =>
        MagicLinkRequests.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    /// <summary>Counts one link verification under the closed vocabulary of <see cref="MagicLinkVerifyMetricName"/>.</summary>
    /// <param name="outcome">One of <c>ok</c>, <c>wrong_browser</c>, <c>gone</c>, <c>no_membership</c>, <c>disabled</c>.</param>
    public static void RecordMagicLinkVerify(string outcome) =>
        MagicLinkVerifications.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    /// <summary>Counts one link request whose address is shared by more than one account.</summary>
    public static void RecordMagicLinkAmbiguousAddress() => MagicLinkAmbiguousAddresses.Add(1);

    /// <summary>Counts one sign-in link mail under the closed vocabulary of <see cref="MagicLinkMailMetricName"/>.</summary>
    /// <param name="result">One of <c>sent</c>, <c>failed</c>, <c>dropped</c>, <c>suppressed</c>.</param>
    public static void RecordMagicLinkMail(string result) =>
        MagicLinkMails.Add(1, new KeyValuePair<string, object?>("result", result));
}
