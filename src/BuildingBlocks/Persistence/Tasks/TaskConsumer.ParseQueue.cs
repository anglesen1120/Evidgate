using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Persistence.Tasks;

/// <summary>
/// The parse-queue side of the consumer: the slots-in-use gauge and the immediate re-poll that keeps a one-row claim
/// from capping a parse slot at one task per poll interval.
/// </summary>
public sealed partial class TaskConsumer
{
    private static readonly Meter ParseMeter = new(TaskQueueMetrics.MeterName);

    private static long s_parseSlotsInUse;

    // Observable only, one instrument per process: the count is static so every consumer instance reports the same
    // in-flight attempts of the process, not a per-instance slice of them.
    private static readonly ObservableGauge<long> ParseSlotsInUse = ParseMeter.CreateObservableGauge(
        TaskQueueMetrics.ParseSlotsInUseGaugeName,
        () => Interlocked.Read(ref s_parseSlotsInUse),
        unit: TaskQueueMetrics.ParseSlotsInUseUnit,
        description: TaskQueueMetrics.ParseSlotsInUseDescription);

    /// <summary>
    /// Whether a finished pass should poll again at once: the fair claim takes one row per pass, so a delay after
    /// every row would cap a parse slot at one task per poll interval. Other queues keep the delay.
    /// </summary>
    private static bool PollsAgainImmediately(string queue, int processed) =>
        processed > 0 && string.Equals(queue, ParseQueueSettings.QueueName, StringComparison.Ordinal);

    /// <summary>
    /// Runs one claimed row and holds a parse slot for exactly as long as the attempt is in flight in this process:
    /// the count rises when the row starts and falls in <c>finally</c>, so a completed, deferred, retried, failed or
    /// dead-lettered attempt all give the slot back.
    /// </summary>
    private async Task<bool> RunCountedAsync(
        string queue,
        TaskClaim claim,
        long claimStarted,
        bool firstInBatch,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(queue, ParseQueueSettings.QueueName, StringComparison.Ordinal))
        {
            return await ExecuteAsync(claim, claimStarted, firstInBatch, cancellationToken).ConfigureAwait(false);
        }

        Interlocked.Increment(ref s_parseSlotsInUse);
        try
        {
            return await ExecuteAsync(claim, claimStarted, firstInBatch, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref s_parseSlotsInUse);
        }
    }
}
