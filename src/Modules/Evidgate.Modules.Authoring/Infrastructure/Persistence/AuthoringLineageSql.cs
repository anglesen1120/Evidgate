namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>
/// The statements merge and split add to the apply: the node of each split original (read before any lock, because an
/// item never changes node), the shared node lock, the one lock over every live case a structural change will move, and
/// the batched lineage insert.
/// </summary>
/// <remarks>
/// Lock order, after the change rows: sibling-group advisory locks, <c>feature_node</c> <c>for share</c>,
/// <c>checklist_item</c> <c>for update</c>, then these cases <c>for update</c> — the writer's rank order, each statement
/// sorted by id.
/// </remarks>
internal static class AuthoringLineageSql
{
    /// <summary>The node of each item; <c>feature_node_id</c> is immutable, so an unlocked read is safe.</summary>
    internal const string ItemNodes = """
        select id, feature_node_id as node_id
          from public.checklist_item
         where org_id = @org_id and project_id = @project_id and id = any(@ids)
        """;

    /// <summary>The nodes a split creates items under, share-locked so none is deleted before the creates land.</summary>
    internal const string LockNodesShared = """
        select id
          from public.feature_node
         where org_id = @org_id and project_id = @project_id and id = any(@ids)
         order by id
           for share
        """;

    /// <summary>Every live case of the items a merge or split empties, in one statement sorted by id.</summary>
    internal const string LockLiveCases = """
        select id, checklist_item_id as item_id, state
          from public.manual_test_case
         where org_id = @org_id and project_id = @project_id
           and checklist_item_id = any(@ids) and deleted_at is null
         order by id
           for update
        """;

    /// <summary>One batched insert of the lineage rows of an apply.</summary>
    internal const string InsertLineage = """
        insert into public.checklist_item_lineage
               (id, org_id, project_id, from_item_id, to_item_id, relation, change_id, batch_id)
        select r.id, @org_id, @project_id, r.from_item_id, r.to_item_id, r.relation, r.change_id, @batch_id
          from jsonb_to_recordset(@rows::jsonb)
               as r(id uuid, from_item_id uuid, to_item_id uuid, relation text, change_id uuid)
        """;
}

/// <summary>The node of one item.</summary>
internal sealed class AuthoringItemNodeRow
{
    /// <summary>The item id.</summary>
    public Guid Id { get; init; }

    /// <summary>The item's node.</summary>
    public Guid NodeId { get; init; }
}

/// <summary>One locked live case and the item it sits under.</summary>
internal sealed class AuthoringLockedCaseRow
{
    /// <summary>The case id.</summary>
    public Guid Id { get; init; }

    /// <summary>The item the case is a live child of.</summary>
    public Guid ItemId { get; init; }

    /// <summary>The case's state now.</summary>
    public string State { get; init; } = string.Empty;
}
