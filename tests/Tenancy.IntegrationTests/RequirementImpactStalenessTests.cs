using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;
using static Tenancy.IntegrationTests.RegistryApi;
using static Tenancy.IntegrationTests.RequirementReviewTestSupport;

namespace Tenancy.IntegrationTests;

/// <summary>Staleness is derived from the pinned version: edits, restores and tracker body changes mark every older pin.</summary>
[Trait("Category", "Docker")]
public sealed class RequirementImpactStalenessTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task EditAndRestore_EveryOlderPinIsRequirementChanged()
    {
        await using var scene = await SceneAsync(fixture);

        var afterEdit = await CoverageAsync(scene);
        afterEdit.GetProperty("stale_link_count").GetInt32().ShouldBe(2);
        foreach (var link in new[] { scene.ItemLink, scene.CaseLink })
        {
            var target = Target(afterEdit, link);
            target.GetProperty("stale").GetBoolean().ShouldBeTrue();
            target.GetProperty("state").GetString().ShouldBe("requirement_changed");
        }

        var restored = await scene.World.Client.SendAsync(
            HttpMethod.Post, RequirementPath(scene.World.Project, scene.Requirement) + "/restore", scene.Caller,
            new { version_id = scene.Version1, reason = "restore the first wording" }, NewKey(), scene.ETag2);
        restored.Status.ShouldBe(HttpStatusCode.OK, restored.ErrorMessage);

        var afterRestore = await CoverageAsync(scene);
        afterRestore.GetProperty("head_version_no").GetInt32().ShouldBe(3);
        afterRestore.GetProperty("stale_link_count").GetInt32().ShouldBe(2);
        foreach (var link in new[] { scene.ItemLink, scene.CaseLink })
        {
            Target(afterRestore, link).GetProperty("state").GetString().ShouldBe("requirement_changed");
        }
    }

    [Fact]
    public async Task TrackerSync_UnchangedFlagsNothing_ChangedBodyMarksEveryOlderPin()
    {
        var source = new SyncFakeSource();
        await using var tracker = await TrackerSyncWorld.StartAsync(fixture, source);
        await tracker.SelectAsync(new TrackerImportFilter("team-1", null, null, null, null, null, null));
        source.Pages[Start] = PageOf(
            null,
            Issue("E1", TrackerItemKind.Epic),
            Issue("S1", TrackerItemKind.Story, "E1", "Pays by card."));
        await tracker.SyncAsync();

        var requirement = await tracker.Fixture.ScalarAsync<Guid>(
            tracker.Database,
            $"""
             select r.id
               from public.requirement r
               join public.tracker_item i
                 on i.org_id = r.org_id and i.project_id = r.project_id and i.id = r.tracker_item_id
              where r.org_id = '{tracker.Org:D}' and r.project_id = '{tracker.Project:D}'
                and r.kind = 'user_story' and i.provider_id = 'S1'
             """);
        var version1 = await RequirementLinkTestData.HeadVersionIdAsync(tracker.World, requirement);
        var targets = await RequirementLinkTestData.SeedAsync(tracker.World);
        var caller = TenancyApiFactory.Resolved(user: tracker.World.User, orgHeader: tracker.Org);
        var itemLink = await CreateLinkAsync(
            tracker.World, caller, requirement, new { checklist_item_id = targets.Item, expected_version_id = version1 });
        var caseLink = await CreateLinkAsync(
            tracker.World, caller, requirement, new { manual_test_case_id = targets.ApprovedCase, expected_version_id = version1 });

        var coverage = await tracker.World.Client.SendAsync(
            HttpMethod.Get, RequirementPath(tracker.Project, requirement) + "/coverage", caller);
        coverage.Status.ShouldBe(HttpStatusCode.OK, coverage.ErrorMessage);
        coverage.Body.GetProperty("stale_link_count").GetInt32().ShouldBe(0);
        foreach (var link in new[] { itemLink, caseLink })
        {
            Target(coverage.Body, link).GetProperty("state").GetString().ShouldBe("current");
        }

        await tracker.SyncAsync();
        var unchanged = await tracker.World.Client.SendAsync(
            HttpMethod.Get, RequirementPath(tracker.Project, requirement) + "/coverage", caller);
        unchanged.Status.ShouldBe(HttpStatusCode.OK, unchanged.ErrorMessage);
        unchanged.Body.GetProperty("stale_link_count").GetInt32().ShouldBe(0);
        foreach (var link in new[] { itemLink, caseLink })
        {
            Target(unchanged.Body, link).GetProperty("state").GetString().ShouldBe("current");
        }

        source.Pages[Start] = PageOf(
            null,
            Issue("E1", TrackerItemKind.Epic),
            Issue("S1", TrackerItemKind.Story, "E1", "Pays by cash."));
        await tracker.SyncAsync();

        var changed = await tracker.World.Client.SendAsync(
            HttpMethod.Get, RequirementPath(tracker.Project, requirement) + "/coverage", caller);
        changed.Status.ShouldBe(HttpStatusCode.OK, changed.ErrorMessage);
        changed.Body.GetProperty("stale_link_count").GetInt32().ShouldBe(2);
        foreach (var link in new[] { itemLink, caseLink })
        {
            Target(changed.Body, link).GetProperty("state").GetString().ShouldBe("requirement_changed");
        }
    }
}
