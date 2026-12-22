using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Acceptance-criterion matching on a re-import: content first, then ordinal while nothing moved, so a reorder, a removal or an insertion
/// never rewrites an unchanged criterion or versions a neighbour.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerImportCriteriaTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TrackerImportCriteriaTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Reimport_ReorderedCriteria_KeepsEveryRowIdAndAppendsNoVersion()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion A.", "Criterion B."));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        var before = await CriterionIdsAsync(world);

        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion B.", "Criterion A."));
        var again = await world.ImportAsync();

        again.Status.ShouldBe(HttpStatusCode.OK);
        again.Count("requirements_created").ShouldBe(0);
        again.Count("requirements_updated").ShouldBe(0);
        (await CriterionIdsAsync(world)).ShouldBe(before);
        (await BodyOfAsync(world, "KEY-S1#AC1")).ShouldBe("Criterion A.");
        (await BodyOfAsync(world, "KEY-S1#AC2")).ShouldBe("Criterion B.");
        (await world.CountAsync("requirement_version")).ShouldBe(3);
    }

    [Fact]
    public async Task Reimport_FirstCriterionRemoved_LeavesItsRowAndTheOthersUntouched()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(
            null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion A.", "Criterion B.", "Criterion C."));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        var before = await CriterionIdsAsync(world);

        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion B.", "Criterion C."));
        var again = await world.ImportAsync();

        again.Status.ShouldBe(HttpStatusCode.OK);
        again.Count("requirements_created").ShouldBe(0);
        again.Count("requirements_updated").ShouldBe(0);
        (await CriterionIdsAsync(world)).ShouldBe(before);
        (await BodyOfAsync(world, "KEY-S1#AC1")).ShouldBe("Criterion A.");
        (await BodyOfAsync(world, "KEY-S1#AC2")).ShouldBe("Criterion B.");
        (await BodyOfAsync(world, "KEY-S1#AC3")).ShouldBe("Criterion C.");
        (await world.CountAsync("requirement_version")).ShouldBe(4);
    }

    [Fact]
    public async Task Reimport_CriterionInsertedAtTheTop_KeepsTheOldOnesAndAddsAFreeOrdinal()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion A.", "Criterion B."));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        var before = await CriterionIdsAsync(world);

        world.Source.Pages[Start] = PageOf(
            null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion C.", "Criterion A.", "Criterion B."));
        var again = await world.ImportAsync();

        again.Status.ShouldBe(HttpStatusCode.OK);
        again.Count("requirements_created").ShouldBe(1);
        again.Count("requirements_updated").ShouldBe(0);
        foreach (var pair in before)
        {
            (await CriterionIdsAsync(world))[pair.Key].ShouldBe(pair.Value);
        }

        (await BodyOfAsync(world, "KEY-S1#AC1")).ShouldBe("Criterion A.");
        (await BodyOfAsync(world, "KEY-S1#AC2")).ShouldBe("Criterion B.");
        (await BodyOfAsync(world, "KEY-S1#AC3")).ShouldBe("Criterion C.");
        (await world.CountAsync("requirement_version")).ShouldBe(4);
    }

    [Fact]
    public async Task Reimport_EditAfterAnInsert_AddsARowAndOverwritesNone()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion A.", "Criterion B."));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        world.Source.Pages[Start] = PageOf(
            null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion C.", "Criterion A.", "Criterion B."));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        var before = await CriterionIdsAsync(world);

        world.Source.Pages[Start] = PageOf(
            null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion C.", "Criterion A2.", "Criterion B."));
        var again = await world.ImportAsync();

        again.Status.ShouldBe(HttpStatusCode.OK);
        again.Count("requirements_created").ShouldBe(1);
        again.Count("requirements_updated").ShouldBe(0);
        var after = await CriterionIdsAsync(world);
        foreach (var pair in before)
        {
            after[pair.Key].ShouldBe(pair.Value);
        }

        (await BodyOfAsync(world, "KEY-S1#AC1")).ShouldBe("Criterion A.");
        (await BodyOfAsync(world, "KEY-S1#AC4")).ShouldBe("Criterion A2.");
    }

    [Fact]
    public async Task Reimport_EditAfterARemoval_AddsARowAndOverwritesNone()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(
            null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion A.", "Criterion B.", "Criterion C."));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion B.", "Criterion C."));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);

        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion B2.", "Criterion C."));
        var again = await world.ImportAsync();

        again.Status.ShouldBe(HttpStatusCode.OK);
        again.Count("requirements_created").ShouldBe(1);
        again.Count("requirements_updated").ShouldBe(0);
        (await BodyOfAsync(world, "KEY-S1#AC1")).ShouldBe("Criterion A.");
        (await BodyOfAsync(world, "KEY-S1#AC2")).ShouldBe("Criterion B.");
        (await BodyOfAsync(world, "KEY-S1#AC4")).ShouldBe("Criterion B2.");
    }

    [Fact]
    public async Task Reimport_CriterionAppendedAfterARemoval_DoesNotTakeTheRemovedRow()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(
            null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion A.", "Criterion B.", "Criterion C."));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion B.", "Criterion C."));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);

        world.Source.Pages[Start] = PageOf(
            null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion B.", "Criterion C.", "Criterion D."));
        var again = await world.ImportAsync();

        again.Status.ShouldBe(HttpStatusCode.OK);
        again.Count("requirements_created").ShouldBe(1);
        again.Count("requirements_updated").ShouldBe(0);
        (await BodyOfAsync(world, "KEY-S1#AC1")).ShouldBe("Criterion A.");
        (await BodyOfAsync(world, "KEY-S1#AC4")).ShouldBe("Criterion D.");
    }

    [Fact]
    public async Task Reimport_CriterionKindAndLabelChangedByAPerson_IsNotDuplicated()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion A."));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        await world.World.Fixture.ExecuteAsync(world.World.Database,
            $"update public.requirement set kind = 'other', external_ref = 'custom-label' where org_id = '{world.World.Org:D}' and external_ref = 'KEY-S1#AC1'");

        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, "Changed body.", "Criterion A."));
        var again = await world.ImportAsync();

        again.Status.ShouldBe(HttpStatusCode.OK);
        again.Count("requirements_created").ShouldBe(0);
        (await world.CountAsync("requirement", $"parent_requirement_id = {world.RequirementOf("KEY-S1")}")).ShouldBe(1);
        (await world.CountAsync("requirement", "kind = 'other' and external_ref = 'custom-label'")).ShouldBe(1);
    }

    [Fact]
    public async Task Reimport_CriterionMovedByAPersonToAnotherParent_IsNotDuplicated()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, null, "Criterion A.", "Criterion B."));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        var manual = await world.World.CreatedAsync(world.World.Create(kind: "spec_section", title: "Manual section"));
        await world.World.Fixture.ExecuteAsync(world.World.Database,
            $"update public.requirement set parent_requirement_id = '{manual.RequirementId:D}' where org_id = '{world.World.Org:D}' and external_ref = 'KEY-S1#AC2'");

        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, "Changed body.", "Criterion A.", "Criterion B."));
        var again = await world.ImportAsync();

        again.Status.ShouldBe(HttpStatusCode.OK);
        again.Count("requirements_created").ShouldBe(0);
        (await world.CountAsync("requirement", "external_ref = 'KEY-S1' and kind = 'user_story'")).ShouldBe(1);
        (await world.CountAsync("requirement", $"tracker_item_id = (select tracker_item_id from public.requirement where org_id = '{world.World.Org:D}' and external_ref = 'KEY-S1' and kind = 'user_story') and id <> {world.RequirementOf("KEY-S1")}")).ShouldBe(2);
        (await world.CountAsync("requirement", $"external_ref = 'KEY-S1#AC2' and parent_requirement_id = '{manual.RequirementId:D}'")).ShouldBe(1);
    }

    private static async Task<Dictionary<string, Guid>> CriterionIdsAsync(TrackerImportWorld world)
    {
        var rows = await world.World.Fixture.ColumnAsync<string>(
            world.World.Database,
            $"""
            select r.external_ref || '|' || r.id
              from public.requirement r
             where r.org_id = '{world.World.Org:D}' and r.kind = 'acceptance_criterion'
             order by r.external_ref
            """);

        return rows
            .Select(row => row.Split('|'))
            .ToDictionary(parts => parts[0], parts => Guid.Parse(parts[1]));
    }

    private static async Task<string?> BodyOfAsync(TrackerImportWorld world, string externalRef) =>
        await world.World.Fixture.ScalarAsync<string>(
            world.World.Database,
            $"""
            select h.body
              from public.requirement r
              join public.requirement_version h
                on h.org_id = r.org_id and h.requirement_id = r.id and h.version_no = r.head_version_no
             where r.org_id = '{world.World.Org:D}' and r.external_ref = '{externalRef}'
            """);
}
