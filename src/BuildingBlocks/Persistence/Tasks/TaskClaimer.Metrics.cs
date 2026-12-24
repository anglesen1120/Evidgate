using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Persistence.Tasks;

/// <summary>
/// The lease-loss instrument of the claim path, kept beside the claimer so the counter is created in
/// the assembly that owns the queue mechanism.
/// </summary>
public sealed partial class TaskClaimer
{
    private static readonly Meter Meter = new(TaskQueueMetrics.MeterName);

    private static readonly Counter<long> LeaseLosses = Meter.CreateCounter<long>(
        TaskQueueMetrics.LeaseLostCounterName,
        unit: TaskQueueMetrics.LeaseLostUnit,
        description: TaskQueueMetrics.LeaseLostDescription);

    private static readonly Histogram<double> ParseWait = Meter.CreateHistogram<double>(
        TaskQueueMetrics.ParseWaitHistogramName,
        unit: TaskQueueMetrics.ParseWaitUnit,
        description: TaskQueueMetrics.ParseWaitDescription);

    /// <summary>
    /// Counts the leases a committed reclaim found expired: requeued rows plus the rows that had used
    /// every attempt and went to <c>dead_letter</c>. Nothing is counted for a rolled-back reclaim.
    /// </summary>
    /// <param name="requeued">Rows the reclaim put back in <c>queued</c>.</param>
    /// <param name="deadLettered">Rows the reclaim moved to <c>dead_letter</c>.</param>
    private static void RecordLeaseLoss(int requeued, int deadLettered)
    {
        var lost = requeued + deadLettered;
        if (lost > 0)
        {
            LeaseLosses.Add(lost);
        }
    }

    /// <summary>
    /// Records the wait of every row a committed fair claim of the parse queue took. The wait is read from the
    /// row's own database stamps: the lease deadline the claim stamped less the lease length is the claim instant,
    /// less <c>available_at</c>, both database time, so no host clock enters it. A negative wait (clock skew between
    /// statements cannot make it large) is clamped to zero. No label is attached: an org id would cardinality-explode
    /// the metric and name a tenant in it.
    /// </summary>
    /// <param name="rows">Rows the fair claim returned.</param>
    private void RecordParseWait(IReadOnlyList<TaskClaim> rows)
    {
        var lease = TimeSpan.FromSeconds(_visibilityTimeoutSeconds);

        foreach (var row in rows)
        {
            var wait = row.LockedUntil - lease - row.AvailableAt;
            ParseWait.Record(wait > TimeSpan.Zero ? wait.TotalSeconds : 0);
        }
    }
}
