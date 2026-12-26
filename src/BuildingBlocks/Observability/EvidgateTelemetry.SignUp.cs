using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>The self-service sign-up instrument.</summary>
public static partial class EvidgateTelemetry
{
    /// <summary>
    /// Counter of sign-up attempts by outcome: <c>created</c> (counted after the commit), <c>already</c> (the account
    /// had its own workspace), <c>closed</c>, <c>full</c>, <c>acceptance_required</c>, <c>acceptance_outdated</c>,
    /// <c>email_unverified</c>, <c>account_disabled</c> or <c>plan_missing</c>. Nothing names a user or an organization.
    /// </summary>
    public const string SignUpMetricName = "evidgate_sign_ups_total";

    private static readonly Counter<long> SignUps = EvidgateMeter.Instance.CreateCounter<long>(
        SignUpMetricName,
        unit: "{request}",
        description: "Self-service sign-up attempts by closed outcome. Never labelled with an address, a user or an organization.");

    /// <summary>Counts one sign-up attempt under the closed vocabulary of <see cref="SignUpMetricName"/>.</summary>
    /// <param name="outcome">One of the outcomes <see cref="SignUpMetricName"/> lists.</param>
    public static void RecordSignUp(string outcome) =>
        SignUps.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}
