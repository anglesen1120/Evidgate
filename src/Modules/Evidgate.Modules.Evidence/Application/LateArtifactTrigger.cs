using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// The late reconcile a change of one run file asks for. A run holding a verdict appends a new revision and leaves the
/// old ones as they were; a run still collecting treats it as an ordinary trigger.
/// </summary>
internal static class LateArtifactTrigger
{
    /// <summary>Writes the trigger on the caller's transaction, once per file and direction.</summary>
    /// <param name="outbox">The writer of the current tenant scope.</param>
    /// <param name="runId">The file's run.</param>
    /// <param name="artifactId">The file.</param>
    /// <param name="withdrawn">True when a file that already counted stops counting; it has its own key, so the trigger of its arrival does not swallow it.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    /// <returns>The enqueue; a key already written is a no-op.</returns>
    public static Task EnqueueAsync(
        IOutboxWriter outbox,
        Guid runId,
        Guid artifactId,
        bool withdrawn,
        CancellationToken cancellationToken)
    {
        var producerId = RawReportProducer.IdFor(artifactId);

        return outbox.TryEnqueueAsync(
            RunReconcileContract.OutboxTaskType,
            RunReconcileContract.LatePayloadJson(runId, producerId),
            RunReconcileContract.AggregateType,
            runId,
            withdrawn
                ? RunReconcileContract.LateIdempotencyKey(runId, producerId, lastSequence: 0)
                : RunReconcileContract.LateBatchIdempotencyKey(runId, producerId, artifactId),
            cancellationToken);
    }
}
