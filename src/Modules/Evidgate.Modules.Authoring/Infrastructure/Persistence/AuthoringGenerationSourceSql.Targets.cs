namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>The reads of the rows a rebuild or translate starts from.</summary>
internal static partial class AuthoringGenerationSourceSql
{
    /// <summary>The live checklist items among the named ids, each with its live node and whether it has live cases.</summary>
    internal const string TargetItems = """
        select c.id as Id, c.feature_node_id as ParentId, c.title as Title, c.description as Description,
               c.priority as Priority, c.state as State, c.source as Source, c.position as Position,
               c.version as Version, n.title as ParentTitle,
               exists (select 1 from public.manual_test_case m
                        where m.org_id = c.org_id and m.project_id = c.project_id and m.checklist_item_id = c.id
                          and m.deleted_at is null) as HasCases
          from public.checklist_item c
          join public.feature_node n
            on n.org_id = c.org_id and n.project_id = c.project_id and n.id = c.feature_node_id
           and n.deleted_at is null
         where c.org_id = @org_id
           and c.project_id = @project_id
           and c.id = any(@ids)
           and c.deleted_at is null
        """;

    /// <summary>The live cases among the named ids, each with its live item and node.</summary>
    internal const string TargetCases = """
        select m.id as Id, m.checklist_item_id as ParentId, m.title as Title, m.description as Description,
               m.precondition as Precondition, m.steps::text as Steps, m.priority as Priority, m.state as State,
               m.source as Source, m.version as Version, c.title as ParentTitle, c.state as ParentState,
               c.feature_node_id as NodeId
          from public.manual_test_case m
          join public.checklist_item c
            on c.org_id = m.org_id and c.project_id = m.project_id and c.id = m.checklist_item_id
           and c.deleted_at is null
          join public.feature_node n
            on n.org_id = c.org_id and n.project_id = c.project_id and n.id = c.feature_node_id
           and n.deleted_at is null
         where m.org_id = @org_id
           and m.project_id = @project_id
           and m.id = any(@ids)
           and m.deleted_at is null
        """;

    /// <summary>One target row, item or case.</summary>
    internal sealed class TargetRow
    {
        /// <summary>The item or case id.</summary>
        public Guid Id { get; init; }

        /// <summary>The node of an item, the item of a case.</summary>
        public Guid ParentId { get; init; }

        /// <summary>The title.</summary>
        public string Title { get; init; } = string.Empty;

        /// <summary>The description, or null.</summary>
        public string? Description { get; init; }

        /// <summary>A case's precondition, or null.</summary>
        public string? Precondition { get; init; }

        /// <summary>A case's steps document, or null.</summary>
        public string? Steps { get; init; }

        /// <summary>The priority.</summary>
        public string Priority { get; init; } = string.Empty;

        /// <summary>The state.</summary>
        public string State { get; init; } = string.Empty;

        /// <summary>Who wrote the row first: <c>manual</c>, <c>ai</c> or <c>import</c>.</summary>
        public string Source { get; init; } = string.Empty;

        /// <summary>An item's position; 0 for a case.</summary>
        public int Position { get; init; }

        /// <summary>The row version; 1 until something changes it.</summary>
        public int Version { get; init; }

        /// <summary>The title of the node or item above.</summary>
        public string ParentTitle { get; init; } = string.Empty;

        /// <summary>The state of a case's item; empty for an item.</summary>
        public string ParentState { get; init; } = string.Empty;

        /// <summary>The node a case's item sits under; empty for an item.</summary>
        public Guid NodeId { get; init; }

        /// <summary>True when an item has live cases.</summary>
        public bool HasCases { get; init; }
    }
}
