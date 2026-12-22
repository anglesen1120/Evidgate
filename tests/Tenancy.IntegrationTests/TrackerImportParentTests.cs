using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Parent and identity reconciliation on a re-import: the main requirement is found whatever kind a person gave it, a
/// changed issue follows the tracker parent, a parent that can never become a requirement stops its children waiting,
/// and two stories naming each other never form a cycle.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerImportParentTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TrackerImportParentTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Reimport_KindChangedByAPerson_ReusesTheSameRequirement()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1"));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        await world.World.Fixture.ExecuteAsync(world.World.Database,
            $"update public.requirement set kind = 'spec_section' where org_id = '{world.World.Org:D}' and external_ref = 'KEY-S1'");

        var again = await world.ImportAsync();

        again.Status.ShouldBe(HttpStatusCode.OK);
        again.Count("requirements_created").ShouldBe(0);
        again.Count("requirements_updated").ShouldBe(0);
        again.Count("issues_unchanged").ShouldBe(1);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1'")).ShouldBe(1);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1' and kind = 'spec_section'")).ShouldBe(1);
        (await world.CountAsync("requirement_version")).ShouldBe(1);
    }

    [Fact]
    public async Task Reimport_ChangedParentNotImportedYet_ClearsTheOldParentAndALaterRunLinksTheNewOne()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("E1", TrackerItemKind.Epic), Issue("S1", TrackerItemKind.Story, "E1"));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);

        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, "E2"));
        var moved = await world.ImportAsync();

        moved.Status.ShouldBe(HttpStatusCode.OK);
        moved.Count("parents_unresolved").ShouldBe(1);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1' and parent_requirement_id is null")).ShouldBe(1);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1' and head_version_no = 1")).ShouldBe(1);
        (await world.CountAsync("requirement_version")).ShouldBe(3);

        world.Source.Pages[Start] = PageOf(null, Issue("E2", TrackerItemKind.Epic), Issue("S1", TrackerItemKind.Story, "E2"));
        var linked = await world.ImportAsync();

        linked.Status.ShouldBe(HttpStatusCode.OK);
        linked.Count("parents_unresolved").ShouldBe(0);
        (await world.CountAsync("requirement", $"external_ref = 'KEY-S1' and parent_requirement_id = {world.RequirementOf("KEY-E2")}")).ShouldBe(1);
        (await world.CountAsync("requirement_version")).ShouldBe(4);
    }

    [Fact]
    public async Task Reimport_ChangedParentRemovedInTheTracker_ClearsTheImportedParent()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("E1", TrackerItemKind.Epic), Issue("S1", TrackerItemKind.Story, "E1"));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);

        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story));
        var again = await world.ImportAsync();

        again.Status.ShouldBe(HttpStatusCode.OK);
        again.Count("parents_unresolved").ShouldBe(0);
        again.Count("requirements_updated").ShouldBe(1);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1' and parent_requirement_id is null")).ShouldBe(1);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1' and head_version_no = 1")).ShouldBe(1);
        (await world.CountAsync("requirement_version")).ShouldBe(3);
    }

    [Fact]
    public async Task Reimport_ChangedIssueWithAPersonsOwnParent_KeepsThatParent()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("E1", TrackerItemKind.Epic), Issue("S1", TrackerItemKind.Story, "E1"));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        var manual = await world.World.CreatedAsync(world.World.Create(kind: "spec_section", title: "Manual section"));
        await world.World.Fixture.ExecuteAsync(world.World.Database,
            $"update public.requirement set parent_requirement_id = '{manual.RequirementId:D}' where org_id = '{world.World.Org:D}' and external_ref = 'KEY-S1'");

        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, "Changed body."));
        var again = await world.ImportAsync();

        again.Status.ShouldBe(HttpStatusCode.OK);
        (await world.CountAsync("requirement", $"external_ref = 'KEY-S1' and parent_requirement_id = '{manual.RequirementId:D}'")).ShouldBe(1);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1' and head_version_no = 2")).ShouldBe(1);
    }

    [Fact]
    public async Task Import_ChildOfABugParent_StopsWaiting()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("P", TrackerItemKind.Bug));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);

        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, "P"));
        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Count("parents_unresolved").ShouldBe(0);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1' and parent_requirement_id is null")).ShouldBe(1);
    }

    [Fact]
    public async Task Import_ChildOfAHiddenEpic_StopsWaiting()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("E1", TrackerItemKind.Epic));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        await world.World.Fixture.ExecuteAsync(world.World.Database,
            $"update public.requirement set deleted_at = now() where org_id = '{world.World.Org:D}' and external_ref = 'KEY-E1'");

        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, "E1"));
        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Count("parents_unresolved").ShouldBe(0);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1' and parent_requirement_id is null")).ShouldBe(1);
    }

    [Fact]
    public async Task Import_TwoStoriesNamingEachOther_ImportsWithOneEdgeAndNoCycle()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(
            null, Issue("A", TrackerItemKind.Story, "B"), Issue("B", TrackerItemKind.Story, "A"));

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Count("issues_read").ShouldBe(2);
        answer.Count("parents_unresolved").ShouldBe(0);
        (await world.CountAsync("requirement", "kind = 'user_story'")).ShouldBe(2);
        (await world.CountAsync(
            "requirement",
            $"""
            external_ref = 'KEY-A' and parent_requirement_id = {world.RequirementOf("KEY-B")}
            and exists (select 1 from public.requirement b
                         where b.org_id = '{world.World.Org:D}' and b.external_ref = 'KEY-B'
                           and b.parent_requirement_id = {world.RequirementOf("KEY-A")})
            """)).ShouldBe(0);
    }
}
