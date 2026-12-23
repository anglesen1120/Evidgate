using System.Globalization;
using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Rebuild and translate actions over HTTP and real PostgreSQL rows.</summary>
[Trait("Category", "Docker")]
public sealed partial class AuthoringGenerationActionTests(PostgresTenancyFixture database)
    : AuthoringGenerationTestBase(database)
{
    [Fact]
    public async Task Rebuild_SupersedesDraftsOnly()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var first = await SeedDraftItemAsync(world, "First draft");
            var second = await SeedDraftItemAsync(world, "Second draft");
            var untouched = await SeedDraftItemAsync(world, "Untouched draft");
            var untouchedBefore = await RowsAsync(world, "checklist_item", untouched);
            var targets = Ordered(first, second);
            world.Spy.Content = ItemsAnswer("Rebuilt first", "Rebuilt second");

            var generation = await RunActionAsync(
                world, client, ActionBody("rebuild", world.Template, ItemIds, targets));

            (await RunStateAsync(world, generation)).ShouldBe("succeeded ok 500 false false");
            var refs = await OutputRefsAsync(world, client, generation);
            refs.Length.ShouldBe(2);
            await AssertItemRebuiltAsync(world, targets, refs, ["Rebuilt first", "Rebuilt second"]);
            (await RowsAsync(world, "checklist_item", untouched)).ShouldBe(untouchedBefore);
            (await CountWhereAsync(
                world,
                "checklist_item",
                $"feature_node_id = '{world.Node:D}' and state = 'draft' and source = 'ai' and deleted_at is null"))
                .ShouldBe(3, "two targets and the untouched draft stay live, one live draft per target");
        });
    }

    [Fact]
    public async Task RebuildCases_SupersedesDraftsOnly()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var parent = await SeedItemAsync(world, "Parent item");
            var first = await SeedCaseAsync(world, parent, "Case A");
            var second = await SeedCaseAsync(world, parent, "Case B");
            var untouched = await SeedCaseAsync(world, parent, "Untouched case");
            var untouchedBefore = await RowsAsync(world, "manual_test_case", untouched);
            var targets = Ordered(first, second);
            var template = await SeedTestCaseTemplateAsync(world);
            world.Spy.Content = CasesAnswer(
                Case(parent, "Rebuilt A", ("Rebuilt step", "Works")),
                Case(parent, "Rebuilt B", ("Second step", "Works")));

            var generation = await RunActionAsync(
                world, client, ActionBody("rebuild", template, CaseIds, targets));

            (await RunStateAsync(world, generation)).ShouldBe("succeeded ok 500 false false");
            var refs = await OutputRefsAsync(world, client, generation);
            refs.Length.ShouldBe(2);
            for (var index = 0; index < targets.Length; index++)
            {
                var title = index == 0 ? "Rebuilt A" : "Rebuilt B";
                var oldId = targets[index];
                refs[index].GetProperty("replaces_entity_id").GetGuid().ShouldBe(oldId);
                var newId = refs[index].GetProperty("entity_id").GetGuid();
                newId.ShouldNotBe(oldId);
                (await DeletedAsync(world, "manual_test_case", oldId)).ShouldBeTrue();
                (await LiveDraftAsync(world, "manual_test_case", newId, "checklist_item_id", parent)).ShouldBeTrue();
                (await ScalarStringAsync(
                    world,
                    $"select title from public.manual_test_case where id = '{newId:D}'")).ShouldBe(title);
                (await VersionsAsync(world, oldId, "delete", "rebuilt")).ShouldBe(1);
            }

            var batchCount = await CountAsync(
                world,
                $"select count(distinct batch_id)::int from public.authoring_version where org_id = '{world.Org:D}' and entity_id in ('{refs[0].GetProperty("entity_id").GetGuid():D}', '{refs[1].GetProperty("entity_id").GetGuid():D}')");
            batchCount.ShouldBe(1);
            (await RowsAsync(world, "manual_test_case", untouched)).ShouldBe(untouchedBefore);
            (await CountWhereAsync(
                world,
                "manual_test_case",
                $"checklist_item_id = '{parent:D}' and state = 'draft' and deleted_at is null"))
                .ShouldBe(3);
        });
    }

    [Theory]
    [InlineData("checklist_item")]
    [InlineData("manual_test_case")]
    public async Task Rebuild_EditedDraftNeedsConfirmation(string kind)
    {
        await WithWorldAsync(async (world, client) =>
        {
            var isItem = kind == "checklist_item";
            var parent = isItem ? Guid.Empty : await SeedItemAsync(world, "Parent item");
            var target = isItem
                ? await SeedDraftItemAsync(world, "Edited item draft")
                : await SeedCaseAsync(world, parent, "Edited case draft");
            if (isItem)
            {
                await EditItemAsync(world, client, target, "Edited item draft");
            }
            else
            {
                await EditCaseAsync(world, client, target, "Edited case draft");
            }

            var list = isItem ? ItemIds : CaseIds;
            var template = isItem ? world.Template : await SeedTestCaseTemplateAsync(world);
            world.Spy.Content = isItem
                ? ItemsAnswer("Rebuilt edited item")
                : CasesAnswer(Case(parent, "Rebuilt edited case", ("Open", "Works")));
            var before = await FootprintAsync(world);
            var calls = world.Spy.InvokeCalls;

            var refused = await PostAsync(
                world, client, ActionBody("rebuild", template, list, [target]));
            var (path, reason) = Refusal(refused);
            path.ShouldBe($"/{list}/0");
            reason.ShouldBe("draft_edited");
            (await FootprintAsync(world)).ShouldBe(before);
            world.Spy.InvokeCalls.ShouldBe(calls);

            var confirmed = await RunActionAsync(
                world, client, ActionBody("rebuild", template, list, [target], confirmEdited: true));
            (await RunStateAsync(world, confirmed)).ShouldBe("succeeded ok 500 false false");
            var refs = await OutputRefsAsync(world, client, confirmed);
            refs.ShouldHaveSingleItem().GetProperty("replaces_entity_id").GetGuid().ShouldBe(target);
            (await DeletedAsync(world, kind, target)).ShouldBeTrue();
            (await VersionsAsync(world, target, "delete", "rebuilt")).ShouldBe(1);
        });
    }

    private async Task AssertItemRebuiltAsync(
        World world,
        Guid[] targets,
        JsonElement[] refs,
        string[] titles)
    {
        for (var index = 0; index < targets.Length; index++)
        {
            var oldId = targets[index];
            refs[index].GetProperty("replaces_entity_id").GetGuid().ShouldBe(oldId);
            var newId = refs[index].GetProperty("entity_id").GetGuid();
            newId.ShouldNotBe(oldId);
            (await DeletedAsync(world, "checklist_item", oldId)).ShouldBeTrue();
            var facts = await ScalarStringAsync(
                world,
                $"select concat_ws('|', (o.position = n.position)::text, n.state, n.source, (n.deleted_at is null)::text, n.title) "
                + $"from public.checklist_item o join public.checklist_item n on n.id = '{newId:D}' where o.id = '{oldId:D}'");
            facts.ShouldBe(string.Create(CultureInfo.InvariantCulture, $"true|draft|ai|true|{titles[index]}"));
            (await VersionsAsync(world, oldId, "delete", "rebuilt")).ShouldBe(1);
        }

        var batchCount = await CountAsync(
            world,
            $"select count(distinct batch_id)::int from public.authoring_version where org_id = '{world.Org:D}' and entity_id in ('{refs[0].GetProperty("entity_id").GetGuid():D}', '{refs[1].GetProperty("entity_id").GetGuid():D}')");
        batchCount.ShouldBe(1);
    }

    private Task<bool> DeletedAsync(World world, string table, Guid id) =>
        Fixture.ScalarAsync<bool>(
            world.Database,
            $"select deleted_at is not null from public.{table} where id = '{id:D}'");

    private Task<bool> LiveDraftAsync(World world, string table, Guid id, string parentColumn, Guid parent) =>
        Fixture.ScalarAsync<bool>(
            world.Database,
            $"select deleted_at is null and state = 'draft' and source = 'ai' and {parentColumn} = '{parent:D}' "
            + $"from public.{table} where id = '{id:D}'");

    private Task<string> ScalarStringAsync(World world, string sql) =>
        Fixture.ScalarAsync<string>(world.Database, sql);
}
