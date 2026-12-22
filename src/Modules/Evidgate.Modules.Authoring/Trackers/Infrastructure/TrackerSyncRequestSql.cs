namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// The statements of the sync claim, the status read and the platform sweep. Every row statement names <c>org_id</c>
/// from the open scope, so RLS and the predicate agree; the two sweep reads are the definers migration 0143 grants
/// to the sweep role alone.
/// </summary>
internal static class TrackerSyncRequestSql
{
    /// <summary>
    /// The status read. An idle row or one whose lease has run out reports <c>idle</c> with no trigger, whatever the
    /// stored claim said: a crashed run leaves its lease behind and must not block the next request forever.
    /// </summary>
    internal const string Read = """
        select case when run_state <> 'idle' and lease_until > now() then run_state else 'idle' end as state,
               case when run_state <> 'idle' and lease_until > now() then run_trigger end as "trigger",
               next_sync_at,
               last_finished_at,
               last_completed_at,
               last_outcome,
               last_reason,
               last_counts::text as last_counts
          from public.tracker_sync
         where org_id = @org_id
           and project_id = @project_id
           and connection_id = @connection_id
        """;

    /// <summary>
    /// The one conditional claim: a row is taken only while idle or past its lease, so two requesters cannot both win;
    /// the lease is the database clock's now, never a caller's. A scheduled claim also needs the row to be due, so the
    /// sweep never steals a queued manual run that is not due yet. A manual claim runs ahead of the daily time, but not
    /// inside the wait a throttling provider asked for.
    /// </summary>
    internal const string Claim = """
        update public.tracker_sync
           set run_id = @run_id,
               run_state = 'queued',
               run_trigger = @run_trigger,
               lease_until = now() + interval '15 minutes'
         where org_id = @org_id
           and project_id = @project_id
           and connection_id = @connection_id
           and (run_state = 'idle' or lease_until <= now())
           and (next_sync_at <= now() or (@run_trigger = 'manual' and last_reason is distinct from 'throttled'))
        returning connection_id
        """;

    /// <summary>One keyset page of the due connections, read as the sweep role (the function answers ids and due time only).</summary>
    internal const string Due = "select org_id, project_id, connection_id, due_at from evidgate.tracker_sync_due(@after_at, @after_id, @limit)";

    /// <summary>Removes at most <c>@limit</c> consent states a day past their expiry; returns how many were removed.</summary>
    internal const string ConsentSweep = "select evidgate.tracker_consent_sweep(@limit)";
}
