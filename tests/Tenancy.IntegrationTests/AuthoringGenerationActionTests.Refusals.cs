using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The rebuild request refusals: each leaves every row and the provider untouched.</summary>
public sealed partial class AuthoringGenerationActionTests
{
    [Theory]
    [InlineData("checklist_item", "active", "ai", false, false, false)]
    [InlineData("checklist_item", "draft", "manual", false, false, false)]
    [InlineData("checklist_item", "draft", "import", false, false, false)]
    [InlineData("checklist_item", "draft", "ai", true, false, false)]
    [InlineData("checklist_item", "draft", "ai", false, true, false)]
    [InlineData("checklist_item", "draft", "ai", false, false, true)]
    [InlineData("manual_test_case", "approved", "ai", false, false, false)]
    [InlineData("manual_test_case", "draft", "manual", false, false, false)]
    [InlineData("manual_test_case", "draft", "import", false, false, false)]
    [InlineData("manual_test_case", "draft", "ai", true, false, false)]
    [InlineData("manual_test_case", "draft", "ai", false, true, false)]
    [InlineData("manual_test_case", "draft", "ai", false, false, true)]
    public async Task Rebuild_RefusesTargetsThatAreNotLiveAiDrafts(
        string kind,
        string state,
        string source,
        bool deleted,
        bool otherProject,
        bool missing)
    {
        await WithWorldAsync(async (world, client) =>
        {
            var isItem = kind == "checklist_item";
            var project = world.Project;
            var node = world.Node;
            if (otherProject)
            {
                (project, node) = await SeedOtherProjectAsync(world);
            }

            var target = missing ? Guid.CreateVersion7() : Guid.Empty;
            if (!missing && isItem)
            {
                target = await SeedDraftItemAsync(world, "Target", state: state, source: source,
                    project: project, node: node, deleted: deleted);
            }
            else if (!missing)
            {
                var parent = await SeedDraftItemAsync(world, "Parent", state: "active", source: "manual",
                    project: project, node: node);
                target = await SeedCaseAsync(world, parent, "Target case", state: state, source: source,
                    project: project, deleted: deleted);
            }

            var list = isItem ? ItemIds : CaseIds;
            var template = isItem ? world.Template : await SeedTestCaseTemplateAsync(world);
            var before = await FootprintAsync(world);
            var refused = await PostAsync(
                world, client, ActionBody("rebuild", template, list, [target]));
            var (path, reason) = Refusal(refused);
            path.ShouldBe($"/{list}/0");
            reason.ShouldBe("not_a_draft");
            (await FootprintAsync(world)).ShouldBe(before);
            world.Spy.InvokeCalls.ShouldBe(0);
        });
    }

    [Theory]
    [InlineData("checklist_item")]
    [InlineData("manual_test_case")]
    public async Task Rebuild_RefusesElevenTargets(string kind)
    {
        await WithWorldAsync(async (world, client) =>
        {
            var isItem = kind == "checklist_item";
            var list = isItem ? ItemIds : CaseIds;
            var ids = Enumerable.Range(0, 11).Select(_ => Guid.CreateVersion7()).ToArray();
            var before = await FootprintAsync(world);
            var refused = await PostAsync(
                world, client, ActionBody("rebuild", world.Template, list, ids));
            var (path, reason) = Refusal(refused);
            path.ShouldBe($"/{list}");
            reason.ShouldBe("too_many_items");
            (await FootprintAsync(world)).ShouldBe(before);
            world.Spy.InvokeCalls.ShouldBe(0);
        });
    }

    [Fact]
    public async Task Rebuild_RefusesMixedKinds()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var body = ActionBody("rebuild", world.Template, ItemIds, [Guid.CreateVersion7()]);
            body[CaseIds] = new[] { Guid.CreateVersion7() };
            var before = await FootprintAsync(world);
            var refused = await PostAsync(world, client, body);
            var (path, reason) = Refusal(refused);
            path.ShouldBe("/manual_case_ids");
            reason.ShouldBe("mixed_kinds");
            (await FootprintAsync(world)).ShouldBe(before);
            world.Spy.InvokeCalls.ShouldBe(0);
        });
    }

    [Fact]
    public async Task Rebuild_RefusesItemWithLiveCases()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var item = await SeedDraftItemAsync(world, "Item with cases");
            await SeedCaseAsync(world, item, "Live case", state: "approved", source: "manual");
            var before = await FootprintAsync(world);
            var refused = await PostAsync(
                world, client, ActionBody("rebuild", world.Template, ItemIds, [item]));
            var (path, reason) = Refusal(refused);
            path.ShouldBe("/checklist_item_ids/0");
            reason.ShouldBe("item_has_cases");
            (await FootprintAsync(world)).ShouldBe(before);
            world.Spy.InvokeCalls.ShouldBe(0);
        });
    }
}
