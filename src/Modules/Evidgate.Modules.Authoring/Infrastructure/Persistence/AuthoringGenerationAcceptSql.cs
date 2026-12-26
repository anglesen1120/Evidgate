namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>
/// The statements of accepting a generation: the locked read that makes the row version and the accepted set atomic
/// with the publication, the two draft locks and the write that records it.
/// </summary>
internal static class AuthoringGenerationAcceptSql
{
    /// <summary>The generation row, locked until the transaction ends so two accepts of one generation queue.</summary>
    internal const string Lock = """
        select g.state as State,
               g.action as Action,
               g.version as Version,
               g.output_refs::text as OutputRefs,
               g.accepted_refs::text as AcceptedRefs,
               g.input_refs::text as InputRefs
          from public.authoring_generation g
         where g.org_id = @org_id
           and g.project_id = @project_id
           and g.id = @id
           for update
        """;

    /// <summary>
    /// Locks the parent nodes of the named drafts before any draft, the order of a single item edit, in one statement
    /// whatever the number of drafts.
    /// </summary>
    internal const string LockDraftParents = """
        select n.id
          from public.feature_node n
         where n.org_id = @org_id
           and n.project_id = @project_id
           and n.id in (select i.feature_node_id
                          from public.checklist_item i
                         where i.org_id = @org_id
                           and i.project_id = @project_id
                           and i.id = any(@ids)
                           and i.deleted_at is null)
         order by n.id
           for share
        """;

    /// <summary>Locks and reads the named live drafts in id order; a deleted or foreign id answers no row.</summary>
    internal const string LockDrafts = """
        select i.id as "ItemId",
               i.feature_node_id as "NodeId",
               i.title as "Title",
               i.description as "Description",
               i.priority as "Priority",
               i.state as "State",
               i.source as "Source",
               i.position as "Position",
               i.version as "Version"
          from public.checklist_item i
         where i.org_id = @org_id
           and i.project_id = @project_id
           and i.id = any(@ids)
           and i.deleted_at is null
         order by i.id
           for update
        """;

    /// <summary>Locks the items the named case drafts sit under, before any case, as a single case edit does.</summary>
    internal const string LockCaseParents = """
        select i.id
          from public.checklist_item i
         where i.org_id = @org_id
           and i.project_id = @project_id
           and i.id in (select m.checklist_item_id
                          from public.manual_test_case m
                         where m.org_id = @org_id
                           and m.project_id = @project_id
                           and m.id = any(@ids)
                           and m.deleted_at is null)
         order by i.id
           for share
        """;

    /// <summary>Locks and reads the named live case drafts in id order; a deleted or foreign id answers no row.</summary>
    internal const string LockCaseDrafts = """
        select m.id as "CaseId",
               m.code as "Code",
               m.checklist_item_id as "ChecklistItemId",
               m.title as "Title",
               m.description as "Description",
               m.precondition as "Precondition",
               m.steps::text as "Steps",
               m.priority as "Priority",
               m.state as "State",
               m.version as "Version"
          from public.manual_test_case m
         where m.org_id = @org_id
           and m.project_id = @project_id
           and m.id = any(@ids)
           and m.deleted_at is null
         order by m.id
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

        /// <summary>The row's action; a result text action has no drafts to accept.</summary>
        public string Action { get; init; } = string.Empty;

        /// <summary>The row version the caller's <c>If-Match</c> names.</summary>
        public int Version { get; init; }

        /// <summary>The drafts the run produced, as stored JSON.</summary>
        public string OutputRefs { get; init; } = "[]";

        /// <summary>The published versions of the drafts accepted so far, as stored JSON, or null before the first accept.</summary>
        public string? AcceptedRefs { get; init; }

        /// <summary>The run's input references, as stored JSON.</summary>
        public string InputRefs { get; init; } = "{}";
    }
}
