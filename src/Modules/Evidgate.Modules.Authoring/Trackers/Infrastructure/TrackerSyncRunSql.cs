namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// The statements of one sync run. Every one names <c>org_id</c>, <c>project_id</c> and <c>connection_id</c>, and every
/// write that belongs to a run names its <c>run_id</c>, so a run that lost its claim changes nothing. None of them
/// reads a credential or writes to a tracker.
/// </summary>
internal static class TrackerSyncRunSql
{
    /// <summary>
    /// Takes the queued run, or a running one whose lease ran out (a redelivered task), in one conditional statement:
    /// a live lease or another run id matches no row, so two deliveries can never both run. The scan is resumable only
    /// when it started within the last day.
    /// </summary>
    internal const string Claim = """
        update public.tracker_sync
           set run_state = 'running',
               lease_until = now() + make_interval(secs => @lease_seconds)
         where org_id = @org_id and project_id = @project_id and connection_id = @connection_id
           and run_id = @run_id
           and (run_state = 'queued' or (run_state = 'running' and lease_until <= now()))
        returning selection::text as selection,
                  selection_hash,
                  lease_until,
                  (scan_started_at is not null and scan_started_at > now() - interval '24 hours') as scan_fresh,
                  scan_cursor,
                  scan_pending::text as scan_pending,
                  scan_counts::text as scan_counts
        """;

    /// <summary>
    /// Starts a new scan: nothing read, no cursor, nothing waiting for a parent. The start is the database's time, the
    /// clock item sightings use, so removal marking never compares two clocks.
    /// </summary>
    internal const string StartScan = """
        update public.tracker_sync
           set scan_started_at = now(),
               scan_cursor = null,
               scan_pending = '[]'::jsonb,
               scan_counts = @counts::jsonb
         where org_id = @org_id and project_id = @project_id and connection_id = @connection_id
           and run_id = @run_id and run_state = 'running'
        """;

    /// <summary>
    /// Locks the sync row and answers who holds it and under which lease, whether that lease is live, the selection and
    /// whether the scan is still open; the caller decides, so a refusal can name its reason.
    /// </summary>
    internal const string Fence = """
        select run_id, run_state, coalesce(lease_until > now(), false) as lease_live, lease_until, selection_hash,
               scan_started_at is not null as scan_open
          from public.tracker_sync
         where org_id = @org_id and project_id = @project_id and connection_id = @connection_id
           for update
        """;

    /// <summary>
    /// Puts an interrupted run back to queued so the queue's redelivery takes it at once; only the claim that still
    /// holds the row does this, and the checkpoint stays.
    /// </summary>
    internal const string Release = """
        update public.tracker_sync
           set run_state = 'queued',
               lease_until = now() + interval '15 minutes'
         where org_id = @org_id and project_id = @project_id and connection_id = @connection_id
           and run_id = @run_id and run_state = 'running' and lease_until = @lease_until
        """;

    /// <summary>The checkpoint a later run continues from; written in the same transaction as the page it describes.</summary>
    internal const string SaveCheckpoint = """
        update public.tracker_sync
           set scan_cursor = @cursor,
               scan_pending = @pending::jsonb,
               scan_counts = @counts::jsonb
         where org_id = @org_id and project_id = @project_id and connection_id = @connection_id
           and run_id = @run_id and run_state = 'running'
        """;

    /// <summary>
    /// Marks the connection's items that the finished scan did not see: items of this selection, not marked yet, whose
    /// last sighting is older than the scan's start. The scan start is read from the run's own row, which must still
    /// be this run's and this selection's, so a superseded or re-targeted run marks nothing.
    /// </summary>
    internal const string MarkRemoved = """
        with scan as (
            select scan_started_at
              from public.tracker_sync
             where org_id = @org_id and project_id = @project_id and connection_id = @connection_id
               and run_id = @run_id and run_state = 'running'
               and selection_hash = @selection_hash
               and scan_started_at is not null)
        update public.tracker_item i
           set removed_at = now()
          from scan
         where i.org_id = @org_id and i.project_id = @project_id and i.connection_id = @connection_id
           and i.selection_hash = @selection_hash
           and i.removed_at is null
           and i.last_seen_at < scan.scan_started_at
        """;

    /// <summary>Releases the claim and records the result.</summary>
    internal const string Finish = """
        update public.tracker_sync
           set run_id = null,
               run_state = 'idle',
               run_trigger = null,
               lease_until = null,
               last_finished_at = @now,
               last_completed_at = case when @completed then @now else last_completed_at end,
               last_outcome = @outcome,
               last_reason = @reason,
               last_counts = @last_counts::jsonb,
               next_sync_at = @next_at,
               scan_started_at = case when @clear_scan then null else scan_started_at end,
               scan_cursor = case when @clear_scan then null else scan_cursor end,
               scan_pending = case when @clear_scan then '[]'::jsonb else scan_pending end,
               scan_counts = case when @clear_scan then '{}'::jsonb else scan_counts end
         where org_id = @org_id and project_id = @project_id and connection_id = @connection_id
           and run_id = @run_id
        """;
}

/// <summary>What <see cref="TrackerSyncRunSql.Claim"/> answers: the stored selection and the checkpoint, as text.</summary>
internal sealed class TrackerSyncClaimRow
{
    public string Selection { get; set; } = string.Empty;

    public string SelectionHash { get; set; } = string.Empty;

    public DateTimeOffset LeaseUntil { get; set; }

    public bool ScanFresh { get; set; }

    public string? ScanCursor { get; set; }

    public string ScanPending { get; set; } = "[]";

    public string ScanCounts { get; set; } = "{}";
}

/// <summary>What <see cref="TrackerSyncRunSql.Fence"/> answers.</summary>
internal sealed class TrackerSyncFenceRow
{
    public Guid? RunId { get; set; }

    public string RunState { get; set; } = string.Empty;

    public bool LeaseLive { get; set; }

    public DateTimeOffset? LeaseUntil { get; set; }

    public string SelectionHash { get; set; } = string.Empty;

    public bool ScanOpen { get; set; }
}
