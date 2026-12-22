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

    /// <summary>
    /// True when the JQL carries its own ORDER BY outside quoted literals: a changing sort field can move an
    /// issue behind the page cursor, so a scan of it cannot tell unseen items from removed ones.
    /// </summary>
    internal static bool HasOwnOrderBy(string? query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return false;
        }

        for (var i = 0; i < query.Length; i++)
        {
            var c = query[i];
            if (c is '\'' or '"')
            {
                i = SkipQuoted(query, i, c);
                continue;
            }

            if (c is not ('o' or 'O')
                || (i > 0 && IsWordChar(query[i - 1]))
                || !query.AsSpan(i + 1).StartsWith("rder", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var afterOrder = i + 5;
            if (afterOrder < query.Length && IsWordChar(query[afterOrder]))
            {
                continue;
            }

            var j = afterOrder;
            while (j < query.Length && char.IsWhiteSpace(query[j]))
            {
                j++;
            }

            if (j == afterOrder
                || j + 1 >= query.Length
                || query[j] is not ('b' or 'B')
                || query[j + 1] is not ('y' or 'Y'))
            {
                continue;
            }

            var afterBy = j + 2;
            if (afterBy >= query.Length || !IsWordChar(query[afterBy]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    // Returns the index of the closing quote, or the last index when the literal is unterminated.
    private static int SkipQuoted(string text, int open, char quote)
    {
        for (var i = open + 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
                continue;
            }

            if (text[i] != quote)
            {
                continue;
            }

            if (i + 1 < text.Length && text[i + 1] == quote)
            {
                i++;
                continue;
            }

            return i;
        }

        return text.Length - 1;
    }
}
