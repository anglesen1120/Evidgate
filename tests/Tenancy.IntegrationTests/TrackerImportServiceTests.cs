using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;

namespace Tenancy.IntegrationTests;

/// <summary>Reads the counters of an import answer.</summary>
internal static class TrackerImportAnswerExtensions
{
    internal static int Count(this ApiAnswer answer, string name) => answer.Body.GetProperty(name).GetInt32();

    internal static bool Flag(this ApiAnswer answer, string name) => answer.Body.GetProperty(name).GetBoolean();

    /// <summary>The string member, or null when it is absent or JSON null.</summary>
    internal static string? Optional(this ApiAnswer answer, string name) =>
        answer.Body.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : null;
}

/// <summary>
/// What an import writes, over the real host and a real PostgreSQL with only the provider source scripted: the mapping of
/// issues to requirements and tracker items, the version rule of a re-import, and the parent link in either arrival order.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerImportServiceTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TrackerImportServiceTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Import_StoryEpicBugAndOther_WritesRequirementsForStoryAndEpicOnly_AndLinksTheTree()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(
            null,
            Issue("E1", TrackerItemKind.Epic),
            Issue("S1", TrackerItemKind.Story, "E1", null, "Pays by card.", "Refunds within three days."),
            Issue("B1", TrackerItemKind.Bug),
            Issue("O1", TrackerItemKind.Other));

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Count("issues_read").ShouldBe(4);
        answer.Count("requirements_created").ShouldBe(4);
        answer.Count("tracker_items").ShouldBe(2);
        answer.Flag("partial").ShouldBeFalse();
        (await world.CountAsync("requirement", "kind = 'epic'")).ShouldBe(1);
        (await world.CountAsync("requirement", "kind = 'user_story'")).ShouldBe(1);
        (await world.CountAsync("requirement", "kind = 'acceptance_criterion'")).ShouldBe(2);
        (await world.CountAsync("tracker_item")).ShouldBe(4);

        // A bug and an issue of another type are tracker items only.
        (await world.CountAsync("requirement", "external_ref in ('KEY-B1', 'KEY-O1')")).ShouldBe(0);
        (await world.CountAsync("tracker_item", "kind in ('bug', 'other')")).ShouldBe(2);

        (await world.CountAsync(
            "requirement",
            $"external_ref = 'KEY-S1' and parent_requirement_id = {world.RequirementOf("KEY-E1")}"))
            .ShouldBe(1);
        (await world.CountAsync(
            "requirement",
            $"external_ref in ('KEY-S1#AC1', 'KEY-S1#AC2') and parent_requirement_id = {world.RequirementOf("KEY-S1")}"))
            .ShouldBe(2);
        (await world.CountAsync("requirement_version", "source = 'tracker'")).ShouldBe(4);
        (await world.CountAsync("requirement", $"project_id <> '{world.World.Project:D}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Reimport_UnchangedIssues_AddsNoVersionAndCreatesNothing()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(
            null, Issue("E1", TrackerItemKind.Epic), Issue("S1", TrackerItemKind.Story, "E1", null, "Pays by card."));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        var versions = await world.CountAsync("requirement_version");

        var again = await world.ImportAsync();

        again.Status.ShouldBe(HttpStatusCode.OK);
        again.Count("requirements_created").ShouldBe(0);
        again.Count("requirements_updated").ShouldBe(0);
        again.Count("issues_unchanged").ShouldBe(2);
        (await world.CountAsync("requirement_version")).ShouldBe(versions);
        (await world.CountAsync("requirement")).ShouldBe(3);
        (await world.CountAsync("tracker_item")).ShouldBe(2);
    }

    [Fact]
    public async Task Reimport_ChangedBody_AppendsOneVersionToThatRequirementOnly()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(
            null, Issue("E1", TrackerItemKind.Epic), Issue("S1", TrackerItemKind.Story, "E1", "First text.", "Pays by card."));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);

        world.Source.Pages[Start] = PageOf(
            null, Issue("E1", TrackerItemKind.Epic), Issue("S1", TrackerItemKind.Story, "E1", "Second text.", "Pays by card."));
        var again = await world.ImportAsync();

        again.Status.ShouldBe(HttpStatusCode.OK);
        again.Count("requirements_updated").ShouldBe(1);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1' and head_version_no = 2")).ShouldBe(1);
        (await world.CountAsync("requirement", "external_ref = 'KEY-E1' and head_version_no = 1")).ShouldBe(1);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1#AC1' and head_version_no = 1")).ShouldBe(1);
        (await world.CountAsync("requirement_version", "source = 'tracker'")).ShouldBe(4);
    }

    [Fact]
    public async Task Import_StoryOnAnEarlierPageThanItsEpic_LinksTheParentWhenTheEpicArrives()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf("c2", Issue("S1", TrackerItemKind.Story, "E1"));
        world.Source.Pages["c2"] = PageOf(null, Issue("E1", TrackerItemKind.Epic));

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Count("parents_unresolved").ShouldBe(0);
        (await world.CountAsync(
            "requirement",
            $"external_ref = 'KEY-S1' and parent_requirement_id = {world.RequirementOf("KEY-E1")}"))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Import_StoryListedBeforeItsEpicOnOnePage_LinksTheParent()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, "E1"), Issue("E1", TrackerItemKind.Epic));

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Count("parents_unresolved").ShouldBe(0);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1' and parent_requirement_id is not null")).ShouldBe(1);
    }

    [Fact]
    public async Task Import_ParentNeverImported_KeepsTheStoryWithoutParentAndCountsIt()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, "MISSING"));

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Count("parents_unresolved").ShouldBe(1);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1' and parent_requirement_id is null")).ShouldBe(1);
    }

    [Fact]
    public async Task Preview_ListsWhatWouldBecomeWhat_AndWritesNothing()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(
            null, Issue("S1", TrackerItemKind.Story, null, null, "Pays by card."), Issue("B1", TrackerItemKind.Bug));

        var preview = await world.PreviewAsync();

        preview.Status.ShouldBe(HttpStatusCode.OK);
        var items = preview.Body.GetProperty("items").EnumerateArray().ToList();
        items.Count.ShouldBe(2);
        items.Single(item => item.GetProperty("key").GetString() == "KEY-S1").GetProperty("becomes").GetString().ShouldBe("requirement");
        items.Single(item => item.GetProperty("key").GetString() == "KEY-B1").GetProperty("becomes").GetString().ShouldBe("tracker_item");
        (await world.CountAsync("requirement")).ShouldBe(0);
        (await world.CountAsync("tracker_item")).ShouldBe(0);
    }

    [Fact]
    public async Task Import_FilterMembers_ReachTheSourceAsValuesOfTheFilter()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null);

        var answer = await world.ImportAsync(new { resource_id = "team-1", query = "checkout", project_ref = "PRJ", bug_label = "defect", acceptance_field = "customfield_10042" });

        answer.Status.ShouldBe(HttpStatusCode.OK);
        var filter = world.Source.Calls.Single().Filter;
        filter.ResourceId.ShouldBe("team-1");
        filter.Query.ShouldBe("checkout");
        filter.ProjectRef.ShouldBe("PRJ");
        filter.BugLabel.ShouldBe("defect");
        filter.AcceptanceField.ShouldBe("customfield_10042");
    }

    [Fact]
    public async Task Resources_Listed_AnswersNoStoreAndTheOfferedResources()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);

        var answer = await world.ResourcesAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Body.GetProperty("resources").EnumerateArray().Single().GetProperty("id").GetString().ShouldBe("team-1");
        answer.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
    }

    [Fact]
    public void ImportSource_DeclaresReadsOnly()
    {
        var names = typeof(ITrackerImportSource).GetMethods().Where(method => !method.IsSpecialName).Select(method => method.Name).Order().ToArray();

        names.ShouldBe(["FetchPageAsync", "ListResourcesAsync"]);
    }
}
