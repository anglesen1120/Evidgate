namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>The reads a generation builds its inputs from, at request time and again when the run starts.</summary>
internal static partial class AuthoringGenerationSourceSql
{
    /// <summary>The live checklist items of one project among the named ids, each with its live node.</summary>
    internal const string Items = """
        select c.id as Id, c.feature_node_id as NodeId, c.title as Title, c.description as Description,
               c.priority as Priority, c.state as State, n.title as NodeTitle
          from public.checklist_item c
          join public.feature_node n
            on n.org_id = c.org_id and n.project_id = c.project_id and n.id = c.feature_node_id
           and n.deleted_at is null
         where c.org_id = @org_id
           and c.project_id = @project_id
           and c.id = any(@ids)
           and c.deleted_at is null
        """;

    /// <summary>One item as a test-case run reads it.</summary>
    internal sealed class ItemRow
    {
        /// <summary>The item id.</summary>
        public Guid Id { get; init; }

        /// <summary>The node the item sits under.</summary>
        public Guid NodeId { get; init; }

        /// <summary>The item title.</summary>
        public string Title { get; init; } = string.Empty;

        /// <summary>The item description, or null.</summary>
        public string? Description { get; init; }

        /// <summary>The item priority.</summary>
        public string Priority { get; init; } = string.Empty;

        /// <summary>The item state.</summary>
        public string State { get; init; } = string.Empty;

        /// <summary>The node title.</summary>
        public string NodeTitle { get; init; } = string.Empty;
    }
}
