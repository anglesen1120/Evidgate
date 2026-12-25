using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>The meters of agent job leases. No organization, pool, job or agent id is ever a label.</summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Counter of job claims, labelled with <c>result</c>: <c>claimed</c> or <c>empty</c>.</summary>
    public const string JobClaimsMetricName = "evidgate_job_claims_total";

    /// <summary>
    /// Counter of expired job leases, labelled with the <c>state</c> the job moved to (<c>queued</c>, <c>lost</c> or
    /// <c>finished</c>) and the <c>source</c> that noticed the expiry (<c>claim</c> or <c>sweep</c>).
    /// </summary>
    public const string JobLeasesExpiredMetricName = "evidgate_job_leases_expired_total";

    /// <summary>The <c>source</c> label of a lease a claim freed on its way.</summary>
    public const string JobLeaseSourceClaim = "claim";

    /// <summary>The <c>source</c> label of a lease the expired-lease sweep freed.</summary>
    public const string JobLeaseSourceSweep = "sweep";

    /// <summary>Histogram of the seconds one claim took inside its handler.</summary>
    public const string JobClaimDurationMetricName = "evidgate_job_claim_duration_seconds";

    private static readonly Counter<long> JobClaims = EvidgateMeter.Instance.CreateCounter<long>(
        JobClaimsMetricName,
        unit: "{claim}",
        description: "Job claims by result.");

    private static readonly Counter<long> JobLeasesExpired = EvidgateMeter.Instance.CreateCounter<long>(
        JobLeasesExpiredMetricName,
        unit: "{lease}",
        description: "Expired job leases by the state the job moved to and the source that freed them.");

    private static readonly Histogram<double> JobClaimDuration = EvidgateMeter.Instance.CreateHistogram<double>(
        JobClaimDurationMetricName,
        unit: "s",
        description: "Seconds one job claim took.");

    /// <summary>Records one answered claim.</summary>
    /// <param name="claimed">True when a job was handed out.</param>
    /// <param name="duration">The time the claim took.</param>
    public static void RecordJobClaim(bool claimed, TimeSpan duration)
    {
        JobClaims.Add(1, new KeyValuePair<string, object?>("result", claimed ? "claimed" : "empty"));
        JobClaimDuration.Record(duration.TotalSeconds);
    }

    /// <summary>Records one lease that expired and was freed.</summary>
    /// <param name="state">The job state the expiry left, one of the three above.</param>
    /// <param name="source"><see cref="JobLeaseSourceClaim"/> or <see cref="JobLeaseSourceSweep"/>.</param>
    public static void RecordJobLeaseExpired(string state, string source) =>
        JobLeasesExpired.Add(
            1,
            new KeyValuePair<string, object?>("state", state),
            new KeyValuePair<string, object?>("source", source));
}
