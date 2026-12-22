using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using static Tenancy.IntegrationTests.RequirementReviewTestSupport;

namespace Tenancy.IntegrationTests;

/// <summary>Relink one stale link and dismiss another: counts, stored actor and reason, repeat answers and reopening.</summary>
[Trait("Category", "Docker")]
public sealed class RequirementLinkReviewTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task RelinkAndDismiss_CountsActorReasonRepeatAndReopen()
    {
        await using var scene = await SceneAsync(fixture);
        var world = scene.World;
        var auditsBefore = await AuditCountAsync(scene);
        var staleBefore = (await CoverageAsync(scene)).GetProperty("stale_link_count").GetInt32();
        staleBefore.ShouldBe(2);

        var relinked = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "relink"), scene.Caller,
            RelinkBody(scene, scene.Version1, scene.Version2), NewKey());
        relinked.Status.ShouldBe(HttpStatusCode.OK, relinked.ErrorMessage);
        relinked.Id("link_id").ShouldBe(scene.ItemLink);
        relinked.Id("requirement_id").ShouldBe(scene.Requirement);
        relinked.Id("version_id").ShouldBe(scene.Version2);
        relinked.Body.GetProperty("version_no").GetInt32().ShouldBe(2);
        relinked.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
        (await AuditCountAsync(scene, "authoring.requirement_link.relink")).ShouldBe(1);

        var afterRelink = await CoverageAsync(scene);
        afterRelink.GetProperty("stale_link_count").GetInt32().ShouldBe(1);
        Target(afterRelink, scene.ItemLink).GetProperty("state").GetString().ShouldBe("current");
        Target(afterRelink, scene.ItemLink).GetProperty("review").ValueKind.ShouldBe(JsonValueKind.Null);
        Target(afterRelink, scene.CaseLink).GetProperty("state").GetString().ShouldBe("requirement_changed");

        const string Reason = "The v1 wording is still accurate for this checklist item.";
        var dismissed = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.CaseLink, "dismiss"), scene.Caller,
            DismissBody(scene, scene.Version1, scene.Version2, Reason), NewKey());
        dismissed.Status.ShouldBe(HttpStatusCode.Created, dismissed.ErrorMessage);
        dismissed.Id("link_id").ShouldBe(scene.CaseLink);
        dismissed.Id("requirement_id").ShouldBe(scene.Requirement);
        dismissed.Id("pinned_version_id").ShouldBe(scene.Version1);
        dismissed.Id("reviewed_version_id").ShouldBe(scene.Version2);
        dismissed.Body.GetProperty("reviewed_version_no").GetInt32().ShouldBe(2);
        dismissed.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
        (await AuditCountAsync(scene, "authoring.requirement_link.dismiss")).ShouldBe(1);
        (await AuditCountAsync(scene)).ShouldBe(auditsBefore + 2);
        (await ReviewCountAsync(scene, scene.CaseLink)).ShouldBe(1);

        var membership = await world.MembershipAsync();
        var stored = await world.Fixture.ScalarAsync<string>(
            world.Database,
            $"select concat_ws('|', reason, reviewed_by_membership_id::text) from public.requirement_link_review where link_id = '{scene.CaseLink:D}'");
        stored.ShouldBe($"{Reason}|{membership:D}");

        var afterDismiss = await CoverageAsync(scene);
        afterDismiss.GetProperty("stale_link_count").GetInt32().ShouldBe(1);
        afterDismiss.GetProperty("reviewed_stale_link_count").GetInt32().ShouldBe(1);
        afterDismiss.GetProperty("link_count").GetInt32().ShouldBe(2);
        var reviewedTarget = Target(afterDismiss, scene.CaseLink);
        reviewedTarget.GetProperty("stale").GetBoolean().ShouldBeTrue();
        reviewedTarget.GetProperty("state").GetString().ShouldBe("requirement_changed");
        reviewedTarget.GetProperty("review").GetProperty("reason").GetString().ShouldBe(Reason);
        reviewedTarget.GetProperty("review").GetProperty("reviewed_by_membership_id").GetGuid().ShouldBe(membership);
        reviewedTarget.GetProperty("review").GetProperty("reviewed_at").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.MinValue);

        var repeat = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.CaseLink, "dismiss"), scene.Caller,
            DismissBody(scene, scene.Version1, scene.Version2, Reason), NewKey());
        repeat.Status.ShouldBe(HttpStatusCode.OK, repeat.ErrorMessage);
        repeat.Body.GetProperty("changed").GetBoolean().ShouldBeFalse();
        (await ReviewCountAsync(scene, scene.CaseLink)).ShouldBe(1);
        (await AuditCountAsync(scene, "authoring.requirement_link.dismiss")).ShouldBe(1);

        var otherReason = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.CaseLink, "dismiss"), scene.Caller,
            DismissBody(scene, scene.Version1, scene.Version2, "Another reason entirely."), NewKey());
        otherReason.Status.ShouldBe(HttpStatusCode.Conflict);
        (await ReviewCountAsync(scene, scene.CaseLink)).ShouldBe(1);
        var keptReason = await world.Fixture.ScalarAsync<string>(
            world.Database, $"select reason from public.requirement_link_review where link_id = '{scene.CaseLink:D}'");
        keptReason.ShouldBe(Reason);

        var nextVersion = await world.Client.SendAsync(
            HttpMethod.Patch, RequirementPath(world.Project, scene.Requirement), scene.Caller,
            new { body = "A third head version." }, NewKey(), scene.ETag2);
        nextVersion.Status.ShouldBe(HttpStatusCode.OK, nextVersion.ErrorMessage);

        var reopened = await CoverageAsync(scene);
        reopened.GetProperty("head_version_no").GetInt32().ShouldBe(3);
        reopened.GetProperty("stale_link_count").GetInt32().ShouldBe(2);
        reopened.GetProperty("reviewed_stale_link_count").GetInt32().ShouldBe(0);
        var caseTarget = Target(reopened, scene.CaseLink);
        caseTarget.GetProperty("stale").GetBoolean().ShouldBeTrue();
        caseTarget.GetProperty("state").GetString().ShouldBe("requirement_changed");
        caseTarget.GetProperty("review").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task UnlinkKeepsTheReview_AndALinkOfAnotherRequirementIs404()
    {
        await using var scene = await SceneAsync(fixture);
        var world = scene.World;

        var created = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.Project:D}/authoring/requirements", scene.Caller,
            new { kind = "user_story", title = "Refund", body = RequirementTestWorld.Body }, NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var other = created.Id("requirement_id");
        var otherLink = await CreateLinkAsync(
            world, scene.Caller, other,
            new { checklist_item_id = scene.Targets.Item, expected_version_id = created.Id("version_id") });

        var borrowed = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, otherLink, "dismiss"), scene.Caller,
            DismissBody(scene, scene.Version1, scene.Version2, "a link of another requirement"), NewKey());
        borrowed.Status.ShouldBe(HttpStatusCode.NotFound, borrowed.ErrorMessage);
        (await ReviewCountAsync(scene)).ShouldBe(0);

        var dismissed = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "dismiss"), scene.Caller,
            DismissBody(scene, scene.Version1, scene.Version2, "kept after the link goes"), NewKey());
        dismissed.Status.ShouldBe(HttpStatusCode.Created, dismissed.ErrorMessage);

        var unlinked = await world.Client.SendAsync(
            HttpMethod.Delete, RequirementPath(world.Project, scene.Requirement) + $"/links/{scene.ItemLink:D}",
            scene.Caller, null, NewKey());
        unlinked.Status.ShouldBe(HttpStatusCode.NoContent, unlinked.ErrorMessage);
        (await ReviewCountAsync(scene, scene.ItemLink)).ShouldBe(1);
    }
}
