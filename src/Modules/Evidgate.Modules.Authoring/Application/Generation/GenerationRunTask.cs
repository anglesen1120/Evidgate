using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Outbox;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>The payload of a generation run task (<c>{"generation_id": ...}</c>). The tenant comes from the task row.</summary>
/// <param name="GenerationId">The queued generation row to execute.</param>
internal sealed record GenerationRunPayload(Guid GenerationId);

/// <summary>The task type and the one enqueue of the generation run.</summary>
internal static class GenerationRunTask
{
    /// <summary>The <c>task_type</c> the run handler consumes.</summary>
    internal const string TaskType = "authoring_generation_run";

    private const string AggregateType = "authoring_generation";

    /// <summary>
    /// Enqueues the run of one queued generation in the caller's open tenant transaction, so the row and its task
    /// commit together. The dedupe key is per generation: a replayed request enqueues nothing twice.
    /// </summary>
    /// <param name="outbox">The outbox writer bound to the caller's transaction.</param>
    /// <param name="generationId">The queued generation.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The outbox row id.</returns>
    internal static Task<Guid> EnqueueAsync(IOutboxWriter outbox, Guid generationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outbox);

        return outbox.EnqueueAsync(
            TaskType,
            JsonSerializer.Serialize(new { generation_id = generationId }),
            AggregateType,
            generationId,
            $"authoring:generation:{generationId:D}:run",
            cancellationToken);
    }
}
