namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// The statements of one import page. Every one names <c>org_id</c> and <c>project_id</c>, so a row of another project
/// is never matched even before row level security answers. No statement writes to a tracker or reads a credential.
/// </summary>
internal static class TrackerImportSql
{
    /// <summary>
    /// Stores or refreshes the cached item of one upstream issue and answers its id and the hash it held before, so
    /// the caller can tell a changed issue from an unchanged one. A removed mark is cleared because the issue was seen,
    /// and the item takes the hash of the selection that saw it. <c>last_seen_at</c> is the database's own time, so
    /// units of a long run are stamped when they commit.
    /// </summary>
    internal const string UpsertItem = """
        with prev as (
            select content_hash
              from public.tracker_item
             where org_id = @org_id and project_id = @project_id
               and connection_id = @connection_id and provider_id = @provider_id),
        up as (
            insert into public.tracker_item
                (id, org_id, project_id, connection_id, provider_id, provider_key, kind, title, url, is_open, content_hash, selection_hash, last_seen_at)
            values
                (@id, @org_id, @project_id, @connection_id, @provider_id, @provider_key, @kind, @title, @url, @is_open, @content_hash, @selection_hash, now())
            on conflict (org_id, project_id, connection_id, provider_id) do update set
                provider_key = excluded.provider_key,
                -- An item filed from a failure stays a bug, whatever labels the provider answers for it.
                kind = case when exists (select 1
                                           from public.tracker_issue_operation o
                                          where o.org_id = tracker_item.org_id
                                            and o.project_id = tracker_item.project_id
                                            and o.tracker_item_id = tracker_item.id)
                            then tracker_item.kind else excluded.kind end,
                title = excluded.title,
                url = excluded.url,
                is_open = excluded.is_open,
                content_hash = excluded.content_hash,
                selection_hash = excluded.selection_hash,
                last_seen_at = excluded.last_seen_at,
                removed_at = null
            returning id)
        select up.id as id, (select content_hash from prev) as previous_hash
          from up
        """;

    /// <summary>
    /// The main requirement imported from one tracker item, with its head hash: the row of the item whose parent is not
    /// another row of the same item, whatever kind a person gave it. The provider id of its current parent is answered
    /// when that parent was imported through the same connection, so a parent a person chose stays recognisable.
    /// </summary>
    internal const string RequirementOfItem = """
        select r.id, r.kind, r.title, r.external_ref, r.feature_node_id, r.parent_requirement_id,
               r.version as row_version, r.deleted_at is not null as deleted, h.content_hash,
               (select pt.provider_id
                  from public.requirement pr
                  join public.tracker_item pt
                    on pt.org_id = pr.org_id and pt.project_id = pr.project_id and pt.id = pr.tracker_item_id
                 where pr.org_id = r.org_id and pr.project_id = r.project_id and pr.id = r.parent_requirement_id
                   and pt.connection_id = @connection_id) as imported_parent_provider_id
          from public.requirement r
          join public.requirement_version h
            on h.org_id = r.org_id and h.requirement_id = r.id and h.version_no = r.head_version_no
         where r.org_id = @org_id and r.project_id = @project_id
           and r.tracker_item_id = @item_id
           and not exists (
               select 1
                 from public.requirement p
                where p.org_id = r.org_id and p.project_id = r.project_id
                  and p.tracker_item_id = r.tracker_item_id and p.id = r.parent_requirement_id)
         order by (r.kind in ('user_story', 'epic')) desc,
                  exists (
                      select 1
                        from public.requirement c
                       where c.org_id = r.org_id and c.project_id = r.project_id
                         and c.tracker_item_id = r.tracker_item_id and c.parent_requirement_id = r.id) desc,
                  r.created_at, r.id
         limit 1
        """;

    /// <summary>
    /// The other requirements imported under one tracker item (its criteria, whatever kind, label or parent a person gave
    /// them), hidden ones included; the main requirement itself is excluded by id.
    /// </summary>
    internal const string AcceptanceOfItem = """
        select r.id, r.kind, r.title, r.external_ref, r.feature_node_id, r.parent_requirement_id,
               r.version as row_version, r.deleted_at is not null as deleted, h.content_hash
          from public.requirement r
          join public.requirement_version h
            on h.org_id = r.org_id and h.requirement_id = r.id and h.version_no = r.head_version_no
         where r.org_id = @org_id and r.project_id = @project_id
           and r.tracker_item_id = @item_id and r.id <> @story_id
         order by r.created_at, r.id
        """;

    /// <summary>
    /// The provider ids, among these, of the connection's items that exist but hold no live story or epic requirement
    /// (a bug, another type, or a hidden requirement): a child naming one of them can never be linked.
    /// </summary>
    internal const string ItemsWithoutRequirement = """
        select t.provider_id
          from public.tracker_item t
         where t.org_id = @org_id and t.project_id = @project_id
           and t.connection_id = @connection_id and t.provider_id = any(@provider_ids::text[])
           and not exists (
               select 1
                 from public.requirement r
                where r.org_id = t.org_id and r.project_id = t.project_id and r.tracker_item_id = t.id
                  and r.kind in ('user_story', 'epic') and r.deleted_at is null)
        """;

    /// <summary>The live story or epic requirement of the connection's issue with this provider id, or nothing.</summary>
    internal const string RequirementOfProviderId = """
        select r.id
          from public.requirement r
          join public.tracker_item t
            on t.org_id = r.org_id and t.project_id = r.project_id and t.id = r.tracker_item_id
         where r.org_id = @org_id and r.project_id = @project_id
           and t.connection_id = @connection_id and t.provider_id = @provider_id
           and r.kind in ('user_story', 'epic') and r.deleted_at is null
         limit 1
        """;

    /// <summary>The live story or epic requirements of the connection's issues with these provider ids, one row per match.</summary>
    internal const string RequirementsOfProviderIds = """
        select t.provider_id, r.id
          from public.requirement r
          join public.tracker_item t
            on t.org_id = r.org_id and t.project_id = r.project_id and t.id = r.tracker_item_id
         where r.org_id = @org_id and r.project_id = @project_id
           and t.connection_id = @connection_id and t.provider_id = any(@provider_ids::text[])
           and r.kind in ('user_story', 'epic') and r.deleted_at is null
        """;

    /// <summary>The tracker item id of the connection's issue with this provider id, or nothing.</summary>
    internal const string ItemOfProviderId = """
        select id
          from public.tracker_item
         where org_id = @org_id and project_id = @project_id
           and connection_id = @connection_id and provider_id = @provider_id
        """;

    /// <summary>Locks the connection row for no key update and answers its state; nothing when the project has no such row.</summary>
    internal const string LockConnection = """
        select state
          from public.tracker_connection
         where org_id = @org_id and project_id = @project_id and id = @id
           for no key update
        """;

    /// <summary>True when <c>@child_id</c> is the proposed parent or one of its ancestors, so linking would close a loop.</summary>
    internal const string WouldCloseLoop = """
        with recursive up as (
            select id, parent_requirement_id
              from public.requirement
             where org_id = @org_id and project_id = @project_id and id = @proposed_parent
            union all
            select r.id, r.parent_requirement_id
              from public.requirement r
              join up on r.id = up.parent_requirement_id
             where r.org_id = @org_id and r.project_id = @project_id)
        select exists (select 1 from up where id = @child_id)
        """;
}

/// <summary>What <see cref="TrackerImportSql.UpsertItem"/> answers.</summary>
internal sealed class TrackerItemUpsertRow
{
    public Guid Id { get; set; }

    public string? PreviousHash { get; set; }
}

/// <summary>The requirement an imported provider id resolves to, for the batched parent lookup.</summary>
internal sealed class ProviderRequirementRow
{
    public string ProviderId { get; set; } = string.Empty;

    public Guid Id { get; set; }
}

/// <summary>A requirement of an imported item with the head hash the dedupe compares against.</summary>
internal sealed class ImportedRequirementRow
{
    public Guid Id { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string? ExternalRef { get; set; }

    public Guid? FeatureNodeId { get; set; }

    public Guid? ParentRequirementId { get; set; }

    public int RowVersion { get; set; }

    public bool Deleted { get; set; }

    public string ContentHash { get; set; } = string.Empty;

    /// <summary>The provider id of the current parent when it was imported through this connection, else null.</summary>
    public string? ImportedParentProviderId { get; set; }
}
