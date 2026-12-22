namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>Stores the selection a manual import read with and resets a scan checkpoint when the selection changed.</summary>
internal static class TrackerSelectionSql
{
    /// <summary>
    /// Inserts the connection's sync row, or updates its selection and clears the scan checkpoint only when the hash
    /// differs; a re-import of the same selection changes nothing, so a scan in progress keeps its checkpoint.
    /// </summary>
    internal const string Save = """
        insert into public.tracker_sync
            (org_id, project_id, connection_id, selection, selection_hash, next_sync_at)
        values
            (@org_id, @project_id, @connection_id, @selection::jsonb, @selection_hash, @next_sync_at)
        on conflict (org_id, connection_id) do update set
            selection = excluded.selection,
            selection_hash = excluded.selection_hash,
            scan_started_at = null,
            scan_cursor = null,
            scan_pending = '[]'::jsonb,
            scan_counts = '{}'::jsonb
        where public.tracker_sync.selection_hash <> excluded.selection_hash
        """;
}
