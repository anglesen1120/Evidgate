using Isolation.Tests.Api;
using Npgsql;

namespace Isolation.Tests.RedTeam;

public partial class RedTeamFixture
{
    private static async Task SeedListChangesAsync(NpgsqlConnection db, ListsSide side, CancellationToken cancellationToken)
    {
        for (var number = 1; number <= 2; number++)
        {
            await ExecuteAsync(
                db,
                """
                insert into public.authoring_change
                    (id, org_id, project_id, target_id, change_type, payload, base_version, affected_versions,
                     author_membership_id)
                values (@id, @org, @project, @item, 'comment', jsonb_build_object('body', @body), 1,
                    jsonb_build_object(@item::text, 1), @member)
                """,
                cancellationToken,
                ("id", side.Id($"change-{number}")),
                ("org", side.Org.Id),
                ("project", side.Project.Id),
                ("item", side.Project.AuthoringItemId),
                ("body", $"{side.Tag} change {number}"),
                ("member", side.Org.Admin.MembershipId)).ConfigureAwait(false);
        }
    }

    // The world seeds one row of each of these per project; a second gives the lists a cursor.
    private async Task SeedListAuthoringAsync(NpgsqlConnection db, ListsSide side, CancellationToken cancellationToken)
    {
        await SeedListChangesAsync(db, side, cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(
            db,
            """
            insert into public.requirement_version
                (id, org_id, project_id, requirement_id, version_no, body, content_hash, source, author_membership_id)
            values (@version, @org, @project, @requirement, 2, @tag || ' requirement body', 'sha256:' || @key, 'manual',
                @member);
            insert into public.manual_run_case
                (id, org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position)
            select @run_case, @org, @project, @manual_run, @case, v.id, 2
              from public.authoring_version v
             where v.org_id = @org and v.project_id = @project and v.entity_id = @case
             order by v.version_no desc limit 1;
            insert into public.role_profile_version
                (id, org_id, project_id, profile_id, version_no, content, retired, content_hash, author_membership_id)
            select @profile_version, org_id, project_id, profile_id, 2, content, retired, content_hash, author_membership_id
              from public.role_profile_version
             where org_id = @org and profile_id = @profile and version_no = 1
            """,
            cancellationToken,
            ("version", side.Id("requirement-version")),
            ("run_case", side.Id("run-case")),
            ("profile_version", side.Id("profile-version")),
            ("org", side.Org.Id),
            ("project", side.Project.Id),
            ("requirement", side.Project.AuthoringRequirementId),
            ("manual_run", side.Project.ManualRunIds[0]),
            ("case", side.Project.AuthoringManualCaseId),
            ("profile", side.Project.RoleProfileId),
            ("member", side.Org.Admin.MembershipId),
            ("tag", side.Tag),
            ("key", side.ExecutionKey(5))).ConfigureAwait(false);

        await ReportReadSeed.SeedAsync(
            OwnerConnectionString, side.Org.Id, side.Project.Id, side.Project.AuthoringRequirementId, cancellationToken)
            .ConfigureAwait(false);
        await RoleProfileReadSeed.SeedAsync(
            OwnerConnectionString, side.Org.Id, side.Project.Id, side.Org.Admin.MembershipId, cancellationToken)
            .ConfigureAwait(false);
    }
}
