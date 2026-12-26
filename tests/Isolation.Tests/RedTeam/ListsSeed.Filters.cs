using Npgsql;

namespace Isolation.Tests.RedTeam;

public partial class RedTeamFixture
{
    // A filter's own-value control needs a row behind it. The rerun link and the generation's output are written
    // once by the product and guarded by triggers, so the seed sets them with the triggers off.
    private const string ListFilterTargetsSql =
        """
        set session_replication_role = replica;
        update public.run set parent_run_id = @parent where id = @child;
        update public.authoring_generation
           set output_refs = jsonb_build_array(jsonb_build_object('entity_kind', 'checklist_item', 'entity_id', @item))
         where id = @generation;
        insert into public.tracker_item_link
            (id, org_id, project_id, tracker_item_id, test_case_id, linked_by_membership_id)
        values (@link, @org, @project, @tracker_item, @case, @member);
        set session_replication_role = origin
        """;

    private static Task SeedListFilterTargetsAsync(NpgsqlConnection db, ListsSide side, CancellationToken cancellationToken) =>
        ExecuteAsync(
            db,
            ListFilterTargetsSql,
            cancellationToken,
            ("parent", side.FileRunId),
            ("child", side.AttemptRunId),
            ("item", side.Project.AuthoringItemId),
            ("generation", side.Project.AuthoringGenerationId),
            ("link", side.Id("case-link")),
            ("tracker_item", side.Id("item-1")),
            ("case", side.Project.CaseIds[0]),
            ("org", side.Org.Id),
            ("project", side.Project.Id),
            ("member", side.Org.Admin.MembershipId));
}
