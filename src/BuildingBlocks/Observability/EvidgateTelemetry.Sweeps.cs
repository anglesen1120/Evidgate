using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>The meters of the consistency sweep and what it finds. No organization or batch id is ever a label.</summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Counter of participant passes, labelled with <c>participant</c> and <c>result</c>.</summary>
    public const string ConsistencySweepMetricName = "evidgate_consistency_sweep_total";

    /// <summary>The <c>result</c> of a participant whose writes committed.</summary>
    public const string ConsistencySweepOk = "ok";

    /// <summary>The <c>result</c> of a participant that threw and rolled back.</summary>
    public const string ConsistencySweepFailed = "failed";

    /// <summary>Counter of accepted batches the usage repair left unbilled, labelled with <c>reason</c>.</summary>
    public const string UsageUnbilledBatchesMetricName = "evidgate_usage_unbilled_batches_total";

    /// <summary>The <c>reason</c> of a batch whose month already has an issued statement.</summary>
    public const string UnbilledPeriodClosed = "period_closed";

    /// <summary>The <c>reason</c> of a batch whose billing key already holds a different payload.</summary>
    public const string UnbilledConflict = "conflict";

    private static readonly Counter<long> ConsistencySweepPasses = EvidgateMeter.Instance.CreateCounter<long>(
        ConsistencySweepMetricName,
        unit: "{pass}",
        description: "Consistency sweep participant passes over one organization, by participant and result.");

    private static readonly Counter<long> UsageUnbilledBatches = EvidgateMeter.Instance.CreateCounter<long>(
        UsageUnbilledBatchesMetricName,
        unit: "{batch}",
        description: "Accepted batches the missing-usage repair found without a ledger row and did not bill, by reason.");

    /// <summary>Records one participant pass over one organization.</summary>
    /// <param name="participant">The participant's closed snake_case name.</param>
    /// <param name="result"><see cref="ConsistencySweepOk"/> or <see cref="ConsistencySweepFailed"/>.</param>
    public static void RecordConsistencySweep(string participant, string result) =>
        ConsistencySweepPasses.Add(
            1,
            new KeyValuePair<string, object?>("participant", participant),
            new KeyValuePair<string, object?>("result", result));

    /// <summary>Records one accepted batch left unbilled. A reason outside the closed set collapses to <c>other</c>.</summary>
    /// <param name="reason"><see cref="UnbilledPeriodClosed"/> or <see cref="UnbilledConflict"/>.</param>
    public static void RecordUsageUnbilledBatch(string? reason) =>
        UsageUnbilledBatches.Add(
            1,
            new KeyValuePair<string, object?>(
                "reason",
                reason is UnbilledPeriodClosed or UnbilledConflict ? reason : "other"));
}
