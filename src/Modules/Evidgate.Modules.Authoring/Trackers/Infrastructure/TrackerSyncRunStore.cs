using Evidgate.BuildingBlocks.Persistence.Tenancy;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// The database side of a sync run, over the caller's open tenant scope: claim, fence, checkpoint, removal marks and
/// the fenced finish. Every call is one statement inside one short unit the caller opens and commits; nothing here
/// calls a provider or reads a credential.
/// </summary>
/// <param name="db">The tenant-bound Dapper seam.</param>
internal sealed class TrackerSyncRunStore(ITenantDb db)
{
    /// <summary>
    /// Takes the run for its one claim, or null when another run holds a live lease or no queued run has this id.
    /// </summary>
    internal Task<TrackerSyncClaimRow?> ClaimAsync(
        Guid orgId, Guid projectId, Guid connectionId, Guid runId, TimeSpan lease, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<TrackerSyncClaimRow>(
            TrackerSyncRunSql.Claim,
            new
            {
                org_id = orgId,
                project_id = projectId,
                connection_id = connectionId,
                run_id = runId,
                lease_seconds = lease.TotalSeconds,
            },
            cancellationToken);

    /// <summary>Resets the scan columns to an empty scan starting now.</summary>
    internal async Task StartScanAsync(
        Guid orgId, Guid projectId, Guid connectionId, Guid runId, string countsJson, CancellationToken cancellationToken) =>
        await db.ExecuteAsync(
            TrackerSyncRunSql.StartScan,
            new { org_id = orgId, project_id = projectId, connection_id = connectionId, run_id = runId, counts = countsJson },
            cancellationToken).ConfigureAwait(false);

    /// <summary>Locks the sync row and answers who holds it, whether the lease is live and its selection.</summary>
    internal Task<TrackerSyncFenceRow?> FenceAsync(Guid orgId, Guid projectId, Guid connectionId, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<TrackerSyncFenceRow>(
            TrackerSyncRunSql.Fence,
            new { org_id = orgId, project_id = projectId, connection_id = connectionId },
            cancellationToken);

    /// <summary>Puts this claim's run back to queued; a claim that no longer holds the row changes nothing.</summary>
    internal async Task ReleaseAsync(
        Guid orgId, Guid projectId, Guid connectionId, Guid runId, DateTimeOffset leaseUntil, CancellationToken cancellationToken) =>
        await db.ExecuteAsync(
            TrackerSyncRunSql.Release,
            new { org_id = orgId, project_id = projectId, connection_id = connectionId, run_id = runId, lease_until = leaseUntil },
            cancellationToken).ConfigureAwait(false);

    /// <summary>Stores the checkpoint in the transaction of the page it describes; false when the run no longer holds the row.</summary>
    internal async Task<bool> SaveCheckpointAsync(
        Guid orgId, Guid projectId, Guid connectionId, Guid runId,
        string? cursor, string pendingJson, string countsJson, CancellationToken cancellationToken) =>
        await db.ExecuteAsync(
            TrackerSyncRunSql.SaveCheckpoint,
            new
            {
                org_id = orgId,
                project_id = projectId,
                connection_id = connectionId,
                run_id = runId,
                cursor,
                pending = pendingJson,
                counts = countsJson,
            },
            cancellationToken).ConfigureAwait(false) == 1;

    /// <summary>Marks the items of this selection not seen by the completed scan; answers how many were marked.</summary>
    internal Task<int> MarkRemovedAsync(
        Guid orgId, Guid projectId, Guid connectionId, Guid runId, string selectionHash, CancellationToken cancellationToken) =>
        db.ExecuteAsync(
            TrackerSyncRunSql.MarkRemoved,
            new
            {
                org_id = orgId,
                project_id = projectId,
                connection_id = connectionId,
                run_id = runId,
                selection_hash = selectionHash,
            },
            cancellationToken);

    /// <summary>Releases the claim and records the result, only while <paramref name="runId"/> still holds it.</summary>
    internal async Task<bool> FinishAsync(
        Guid orgId, Guid projectId, Guid connectionId, Guid runId,
        DateTimeOffset now, DateTimeOffset nextAt, string outcome, string? reason, string countsJson,
        bool clearScan, bool completed, CancellationToken cancellationToken) =>
        await db.ExecuteAsync(
            TrackerSyncRunSql.Finish,
            new
            {
                org_id = orgId,
                project_id = projectId,
                connection_id = connectionId,
                run_id = runId,
                now,
                next_at = nextAt,
                outcome,
                reason,
                last_counts = countsJson,
                clear_scan = clearScan,
                completed,
            },
            cancellationToken).ConfigureAwait(false) == 1;
}
