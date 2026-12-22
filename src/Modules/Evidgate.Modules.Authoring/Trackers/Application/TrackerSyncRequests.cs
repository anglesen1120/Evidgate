using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.Modules.Authoring.Contracts;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// A connection's sync row as a status read answers it. An expired lease is already folded into <see cref="State"/>
/// and <see cref="Trigger"/> by the statement, so no caller has to know the lease.
/// </summary>
internal sealed record TrackerSyncState(
    string State,
    string? Trigger,
    DateTimeOffset NextSyncAt,
    DateTimeOffset? LastFinishedAt,
    DateTimeOffset? LastCompletedAt,
    string? LastOutcome,
    string? LastReason,
    TrackerSyncCountsDto Counts);

/// <summary>The sync claim and the status read, over the caller's open tenant scope.</summary>
internal interface ITrackerSyncRequestStore
{
    /// <summary>The connection's sync row, or null when no import has stored a selection for it.</summary>
    Task<TrackerSyncState?> ReadAsync(Guid projectId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>
    /// Moves the row to <c>queued</c> for <paramref name="runId"/> with one conditional update: only an idle row, or one
    /// whose lease has run out, is taken, and a scheduled claim also needs the row to be due. False when another run
    /// holds the claim, the row is not due or no row exists.
    /// </summary>
    Task<bool> ClaimAsync(Guid projectId, Guid connectionId, Guid runId, TrackerSyncTrigger trigger, CancellationToken cancellationToken);
}

/// <summary>The one path that claims a run and queues its task, shared by the sync route and the daily sweep.</summary>
internal static class TrackerSyncRequests
{
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>The aggregate the outbox row belongs to; its id is the connection.</summary>
    internal const string AggregateType = "authoring_tracker_sync";

    /// <summary>
    /// Claims the connection's run and, only when the claim was taken, writes the task to the outbox in the caller's
    /// open transaction, so a rolled back request queues nothing and a coalesced one queues nothing either.
    /// </summary>
    /// <returns>True when a run was queued; false when another run already holds the claim.</returns>
    internal static async Task<bool> ClaimAndEnqueueAsync(
        ITrackerSyncRequestStore store,
        IOutboxWriter outbox,
        Guid orgId,
        Guid projectId,
        Guid connectionId,
        TrackerSyncTrigger trigger,
        CancellationToken cancellationToken)
    {
        var runId = Guid.CreateVersion7();
        if (!await store.ClaimAsync(projectId, connectionId, runId, trigger, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await outbox.EnqueueAsync(
            TrackerSyncTasks.RunType,
            JsonSerializer.Serialize(new TrackerSyncPayload(orgId, projectId, connectionId, runId), Wire),
            AggregateType,
            connectionId,
            TrackerSyncTasks.IdempotencyKey(runId),
            cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>The status of a connection that was never synced: idle, with no times and zero counts.</summary>
    internal static TrackerSyncStatusDto Never { get; } = new("idle", null, null, null, null, null, null, new TrackerSyncCountsDto(0, 0, 0, 0, 0, 0, 0));

    /// <summary>The wire form of <paramref name="state"/>; the only mapping, so no column can reach a response by accident.</summary>
    internal static TrackerSyncStatusDto ToDto(TrackerSyncState? state) => state is null
        ? Never
        : new TrackerSyncStatusDto(
            state.State,
            state.Trigger,
            state.NextSyncAt,
            state.LastFinishedAt,
            state.LastCompletedAt,
            state.LastOutcome,
            state.LastReason,
            state.Counts);
}
