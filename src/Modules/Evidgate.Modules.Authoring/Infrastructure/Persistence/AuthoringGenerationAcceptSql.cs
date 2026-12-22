namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>
/// The two statements of accepting a generation: the locked read that makes the row version and the accepted set
/// atomic with the publication, and the write that records it. Neither returns text a model produced.
/// </summary>
internal static class AuthoringGenerationAcceptSql
{
    /// <summary>The generation row, locked until the transaction ends so two accepts of one generation queue.</summary>
    internal const string Lock = """
        select g.state as State,
               g.version as Version,
               g.output_refs::text as OutputRefs,
               g.accepted_refs::text as AcceptedRefs
          from public.authoring_generation g
         where g.org_id = @org_id
           and g.project_id = @project_id
           and g.id = @id
           for update
        """;

    /// <summary>
    /// Records what an accept published. The first accept sets the time and the member; a later one keeps both and
    /// only replaces the refs with the larger set (the table guard refuses anything else).
    /// </summary>
    internal const string Record = """
        update public.authoring_generation
           set accepted_at = coalesce(accepted_at, clock_timestamp()),
               accepted_by = case when accepted_at is null then cast(@accepted_by as uuid) else accepted_by end,
               accepted_refs = cast(@accepted_refs as jsonb)
         where org_id = @org_id
           and project_id = @project_id
           and id = @id
           and state = 'succeeded'
        """;

    /// <summary>The generation row an accept reads.</summary>
    internal sealed class AcceptRow
    {
        /// <summary>The row's state; only <c>succeeded</c> is accepted.</summary>
        public string State { get; init; } = string.Empty;

        /// <summary>The row version the caller's <c>If-Match</c> names.</summary>
        public int Version { get; init; }

        /// <summary>The drafts the run produced, as stored JSON.</summary>
        public string OutputRefs { get; init; } = "[]";

        /// <summary>The published versions of the drafts accepted so far, as stored JSON, or null before the first accept.</summary>
        public string? AcceptedRefs { get; init; }
    }
}
