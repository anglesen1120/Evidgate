namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>
/// The statements an accept runs for its generated drafts: the parent check of a bug run and the requirement and
/// bug links written to the published rows in the same transaction.
/// </summary>
internal static class AuthoringGenerationAcceptLinkSql
{
    /// <summary>The parent item of each named case, locked, with whether it is still live and active.</summary>
    internal const string LockCaseParents = """
        select m.id as "CaseId", (i.deleted_at is null and i.state = 'active') as "Live"
          from public.manual_test_case m
          join public.checklist_item i
            on i.org_id = m.org_id and i.project_id = m.project_id and i.id = m.checklist_item_id
         where m.org_id = @org_id
           and m.project_id = @project_id
           and m.id = any(@ids)
           and m.deleted_at is null
           for share of i
        """;

    /// <summary>
    /// Links published checklist items to requirements, each pinned to the version the run named. A requirement
    /// deleted since the run matches no row and the accept carries on.
    /// </summary>
    internal const string InsertRequirementLinks = """
        insert into public.requirement_link
          (id, org_id, project_id, requirement_id, requirement_version_id, checklist_item_id, manual_test_case_id,
           linked_by_membership_id)
        select w.id, v.org_id, v.project_id, v.requirement_id, v.id, w.item_id, null, @membership_id
          from unnest(@ids::uuid[], @version_ids::uuid[], @item_ids::uuid[]) as w(id, version_id, item_id)
          join public.requirement_version v
            on v.org_id = @org_id and v.project_id = @project_id and v.id = w.version_id
          join public.requirement r
            on r.org_id = v.org_id and r.project_id = v.project_id and r.id = v.requirement_id
           and r.deleted_at is null
        on conflict do nothing
        """;

    /// <summary>
    /// Links published manual cases to the bug of a regression run. A bug removed since the run matches no row and
    /// the accept carries on.
    /// </summary>
    internal const string InsertBugLinks = """
        insert into public.tracker_item_link
          (id, org_id, project_id, tracker_item_id, manual_test_case_id, test_case_id, linked_by_membership_id)
        select w.id, t.org_id, t.project_id, t.id, w.case_id, null, @membership_id
          from unnest(@ids::uuid[], @case_ids::uuid[]) as w(id, case_id)
          join public.tracker_item t
            on t.org_id = @org_id and t.project_id = @project_id and t.id = @bug_id
           and t.kind = 'bug' and t.removed_at is null
        on conflict on constraint tracker_item_link_target_key do nothing
        """;

    /// <summary>One case's parent item.</summary>
    internal sealed class ParentRow
    {
        /// <summary>The case.</summary>
        public Guid CaseId { get; init; }

        /// <summary>Whether the parent item is live and active.</summary>
        public bool Live { get; init; }
    }
}
