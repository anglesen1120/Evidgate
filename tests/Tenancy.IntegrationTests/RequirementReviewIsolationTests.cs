using System.Net;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using static Tenancy.IntegrationTests.RequirementReviewTestSupport;

namespace Tenancy.IntegrationTests;

/// <summary>Foreign ids, permissions, app-role UPDATE/DELETE refusal and the audit trail holding no reason text.</summary>
[Trait("Category", "Docker")]
public sealed class RequirementReviewIsolationTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task ForeignOrgSiblingProjectAndViewer_AreRefused_NothingWritten()
    {
        await using var scene = await SceneAsync(fixture);
        var world = scene.World;
        // Granting the viewer role is audited itself, so the baseline is taken after it.
        var viewer = await ViewerAsync(fixture, world);
        var auditsBefore = await AuditCountAsync(scene);

        await using var stranger = await RequirementTestWorld.StartAsync(fixture);
        var strangerCaller = TenancyApiFactory.Resolved(user: stranger.User, orgHeader: stranger.Org);
        var foreignRelink = await stranger.Client.SendAsync(
            HttpMethod.Post, LinkPath(stranger.Project, scene.Requirement, scene.ItemLink, "relink"), strangerCaller,
            RelinkBody(scene, scene.Version1, scene.Version2), NewKey());
        foreignRelink.Status.ShouldBe(HttpStatusCode.NotFound);
        var foreignDismiss = await stranger.Client.SendAsync(
            HttpMethod.Post, LinkPath(stranger.Project, scene.Requirement, scene.CaseLink, "dismiss"), strangerCaller,
            DismissBody(scene, scene.Version1, scene.Version2, "foreign org attempt"), NewKey());
        foreignDismiss.Status.ShouldBe(HttpStatusCode.NotFound);

        var siblingRelink = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(world.OtherProject, scene.Requirement, scene.ItemLink, "relink"), scene.Caller,
            RelinkBody(scene, scene.Version1, scene.Version2), NewKey());
        siblingRelink.Status.ShouldBe(HttpStatusCode.NotFound);
        var siblingDismiss = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(world.OtherProject, scene.Requirement, scene.CaseLink, "dismiss"), scene.Caller,
            DismissBody(scene, scene.Version1, scene.Version2, "sibling project attempt"), NewKey());
        siblingDismiss.Status.ShouldBe(HttpStatusCode.NotFound);

        var viewerRelink = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "relink"), viewer,
            RelinkBody(scene, scene.Version1, scene.Version2), NewKey());
        viewerRelink.Status.ShouldBe(HttpStatusCode.Forbidden);
        var viewerDismiss = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.CaseLink, "dismiss"), viewer,
            DismissBody(scene, scene.Version1, scene.Version2, "viewer attempt"), NewKey());
        viewerDismiss.Status.ShouldBe(HttpStatusCode.Forbidden);

        (await ReviewCountAsync(scene)).ShouldBe(0);
        (await LinkPinAsync(scene, scene.ItemLink)).ShouldBe(scene.Version1);
        (await LinkPinAsync(scene, scene.CaseLink)).ShouldBe(scene.Version1);
        (await AuditCountAsync(scene)).ShouldBe(auditsBefore);

        var controlRelink = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "relink"), scene.Caller,
            RelinkBody(scene, scene.Version1, scene.Version2), NewKey());
        controlRelink.Status.ShouldBe(HttpStatusCode.OK, controlRelink.ErrorMessage);
    }

    [Fact]
    public async Task AuditHoldsNoReasonText_AndAppRoleCannotUpdateOrDeleteAReview()
    {
        await using var scene = await SceneAsync(fixture);
        var world = scene.World;
        const string Reason = "Zebrafinch wording still covered for this head.";
        var dismissed = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.CaseLink, "dismiss"), scene.Caller,
            DismissBody(scene, scene.Version1, scene.Version2, Reason), NewKey());
        dismissed.Status.ShouldBe(HttpStatusCode.Created, dismissed.ErrorMessage);
        dismissed.Body.GetRawText().ShouldNotContain(Reason);

        var stored = await world.Fixture.ScalarAsync<string>(
            world.Database,
            $"select reason from public.requirement_link_review where link_id = '{scene.CaseLink:D}'");
        stored.ShouldBe(Reason);
        (await AuditCountAsync(scene, "authoring.requirement_link.dismiss")).ShouldBe(1);
        var auditText = await world.Fixture.ScalarAsync<string>(
            world.Database,
            $"""
             select coalesce(string_agg(
                 concat_ws('|', actor_id::text, action, object_type, object_id, coalesce(request_id, ''),
                           coalesce(trace_id, ''), coalesce(metadata::text, '')), E'\n'), '')
               from public.audit_log where org_id = '{world.Org:D}'
             """);
        auditText.ShouldNotContain(Reason);
        auditText.ShouldNotContain("Zebrafinch");

        var app = fixture.AppConnectionString(world.Database);
        await using (var scope = await TenantScope.BeginAsync(app, world.Org))
        {
            var update = await scope.CaptureErrorAsync(
                $"update public.requirement_link_review set reason = 'changed' where link_id = '{scene.CaseLink:D}'");
            update.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
            var delete = await scope.CaptureErrorAsync(
                $"delete from public.requirement_link_review where link_id = '{scene.CaseLink:D}'");
            delete.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        // The grants refuse the app role first; the trigger is what binds the owner: no UPDATE, erasure may DELETE.
        await using (var owner = await TenantScope.BeginAsync(fixture.OwnerConnectionString(world.Database), world.Org, world.Project))
        {
            var rewrite = await owner.CaptureErrorAsync(
                $"update public.requirement_link_review set reason = 'changed' where link_id = '{scene.CaseLink:D}'");
            rewrite.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }

        await using (var erasure = await TenantScope.BeginAsync(fixture.OwnerConnectionString(world.Database), world.Org, world.Project))
        {
            // Not committed: the assertions below still read the row.
            await erasure.ExecuteAsync($"delete from public.requirement_link_review where link_id = '{scene.CaseLink:D}'");
        }

        (await fixture.HasTablePrivilegeAsync(world.Database, "evidgate_app", "requirement_link_review", "UPDATE")).ShouldBeFalse();
        (await fixture.HasTablePrivilegeAsync(world.Database, "evidgate_app", "requirement_link_review", "DELETE")).ShouldBeFalse();
        (await fixture.HasTablePrivilegeAsync(world.Database, "evidgate_app", "requirement_link_review", "SELECT")).ShouldBeTrue();
        (await fixture.HasTablePrivilegeAsync(world.Database, "evidgate_app", "requirement_link_review", "INSERT")).ShouldBeTrue();
        (await fixture.HasTablePrivilegeAsync(world.Database, "evidgate_operator", "requirement_link_review", "SELECT")).ShouldBeFalse();
        (await fixture.HasTablePrivilegeAsync(world.Database, "evidgate_worker_sched", "requirement_link_review", "SELECT")).ShouldBeFalse();
        (await fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.requirement_link_review where link_id = '{scene.CaseLink:D}'")).ShouldBe(1);
    }
}
