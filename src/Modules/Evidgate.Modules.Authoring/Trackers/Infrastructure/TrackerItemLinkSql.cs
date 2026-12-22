namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// The statements of tracker bug links and the bug list. Every one names <c>org_id</c> and <c>project_id</c>, so a row
/// of another project is never matched even before row level security answers, and none calls a provider.
/// </summary>
internal static class TrackerItemLinkSql
{
    /// <summary>The kind and provider of a live (not removed) item of the project, or nothing.</summary>
    internal const string ItemForLink = """
        select t.kind, c.provider
          from public.tracker_item t
          join public.tracker_connection c
            on c.org_id = t.org_id and c.project_id = t.project_id and c.id = t.connection_id
         where t.org_id = @org_id and t.project_id = @project_id and t.id = @tracker_item_id
           and t.removed_at is null
        """;

    /// <summary>True when the manual case exists in the project and is not soft-deleted.</summary>
    internal const string ManualCaseLive = """
        select exists (
            select 1 from public.manual_test_case m
             where m.org_id = @org_id and m.project_id = @project_id and m.id = @case_id
               and m.deleted_at is null)
        """;

    /// <summary>Inserts one link unless the same pair already exists; answers the new id or nothing.</summary>
    internal const string Insert = """
        insert into public.tracker_item_link
            (id, org_id, project_id, tracker_item_id, manual_test_case_id, test_case_id, linked_by_membership_id)
        values
            (@id, @org_id, @project_id, @tracker_item_id, @manual_test_case_id, @test_case_id, @linked_by_membership_id)
        on conflict on constraint tracker_item_link_target_key do nothing
        returning id
        """;

    /// <summary>Deletes one link of the project; nothing when the id is unknown or of another project.</summary>
    internal const string Delete = """
        delete from public.tracker_item_link
         where org_id = @org_id and project_id = @project_id and id = @id
        returning id
        """;

    /// <summary>One keyset page (oldest first) of the project's live bug items, filtered by key or title.</summary>
    internal const string ListBugs = """
        select t.id, t.provider_key, t.title, t.url, t.is_open, c.provider, t.created_at
          from public.tracker_item t
          join public.tracker_connection c
            on c.org_id = t.org_id and c.project_id = t.project_id and c.id = t.connection_id
         where t.org_id = @org_id and t.project_id = @project_id
           and t.kind = 'bug' and t.removed_at is null
           and (@after_created_at is null or (t.created_at, t.id) > (@after_created_at, @after_id))
           and (@q is null
                or strpos(lower(t.provider_key), lower(@q)) > 0
                or strpos(lower(coalesce(t.title, '')), lower(@q)) > 0)
         order by t.created_at, t.id
         limit @limit
        """;

    /// <summary>At most 201 open-bug links of one manual test case, in link creation order.</summary>
    internal const string ListManualCaseLinks = """
        select l.id as link_id, t.id as tracker_item_id, t.provider_key, t.title, t.url, t.is_open,
               c.provider, t.created_at, t.kind, t.removed_at
          from public.tracker_item_link l
          join public.tracker_item t
            on t.org_id = l.org_id and t.project_id = l.project_id and t.id = l.tracker_item_id
          join public.tracker_connection c
            on c.org_id = t.org_id and c.project_id = t.project_id and c.id = t.connection_id
         where l.org_id = @org_id and l.project_id = @project_id
           and l.manual_test_case_id = @case_id
           and t.kind = 'bug' and t.removed_at is null and t.is_open is distinct from false
         order by l.created_at, l.id
         limit 201
        """;

    /// <summary>At most 201 open-bug links of one catalog test case, in link creation order.</summary>
    internal const string ListCatalogCaseLinks = """
        select l.id as link_id, t.id as tracker_item_id, t.provider_key, t.title, t.url, t.is_open,
               c.provider, t.created_at
          from public.tracker_item_link l
          join public.tracker_item t
            on t.org_id = l.org_id and t.project_id = l.project_id and t.id = l.tracker_item_id
          join public.tracker_connection c
            on c.org_id = t.org_id and c.project_id = t.project_id and c.id = t.connection_id
         where l.org_id = @org_id and l.project_id = @project_id
           and l.test_case_id = @case_id
           and t.kind = 'bug' and t.removed_at is null and t.is_open is distinct from false
         order by l.created_at, l.id
         limit 201
        """;
}

/// <summary>The kind and provider of a live item read before a link is made.</summary>
internal sealed class TrackerItemForLinkRow
{
    public string Kind { get; set; } = string.Empty;

    public string Provider { get; set; } = string.Empty;
}

/// <summary>One row of the project's bug list.</summary>
internal sealed class TrackerBugRow
{
    public Guid Id { get; set; }

    public string ProviderKey { get; set; } = string.Empty;

    public string? Title { get; set; }

    public string? Url { get; set; }

    public bool? IsOpen { get; set; }

    public string Provider { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }
}

/// <summary>One open-bug link row joined with its bug item.</summary>
internal sealed class TrackerItemLinkRow
{
    public Guid LinkId { get; set; }

    public Guid TrackerItemId { get; set; }

    public string ProviderKey { get; set; } = string.Empty;

    public string? Title { get; set; }

    public string? Url { get; set; }

    public bool? IsOpen { get; set; }

    public string Provider { get; set; } = string.Empty;
}
