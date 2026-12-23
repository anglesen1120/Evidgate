using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>What a stored row may hold that the model cannot return: its own bounds, and masked values.</summary>
public sealed partial class AuthoringGenerationActionTests
{
    [Fact]
    public async Task Translate_ItemBeyondTheGeneratedBounds_IsWrittenWhole()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var title = new string('t', 400);
            var description = new string('d', 2_500);
            var source = await SeedDraftItemAsync(
                world, title, state: "active", source: "manual", description: description);
            world.Spy.Content = ItemsAnswer((new string('T', 450), new string('D', 3_000), "medium"));

            var generation = await RunActionAsync(
                world, client, ActionBody("translate", world.Template, ItemIds, [source], targetLanguage: "vi"));

            (await RunStateAsync(world, generation)).ShouldBe("succeeded ok 500 false false");
            var draft = (await OutputRefsAsync(world, client, generation)).ShouldHaveSingleItem()
                .GetProperty("entity_id").GetGuid();
            (await ScalarStringAsync(
                    world,
                    $"select char_length(title) || ' ' || char_length(description) from public.checklist_item where id = '{draft:D}'"))
                .ShouldBe("450 3000");
        });
    }

    [Fact]
    public async Task Translate_CaseWithLongTextAndAnEmptyAction_KeepsBoth()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var parent = await SeedDraftItemAsync(world, "Parent", state: "active", source: "manual");
            var precondition = new string('p', 2_500);
            var source = await SeedCaseAsync(
                world,
                parent,
                "Check the total",
                state: "approved",
                source: "manual",
                precondition: precondition,
                stepsJson: """{"steps":[{"no":1,"action":"","expected":"Total"}]}""");
            var template = await SeedTestCaseTemplateAsync(world);
            world.Spy.Content = CasesAnswer(Case(parent, "Kiểm tra tổng", precondition, null, ("", "Tổng")));

            var generation = await RunActionAsync(
                world, client, ActionBody("translate", template, CaseIds, [source], targetLanguage: "vi"));

            (await RunStateAsync(world, generation)).ShouldBe("succeeded ok 500 false false");
        });
    }

    [Theory]
    [InlineData("translate")]
    [InlineData("rebuild")]
    public async Task TargetedAction_RowWithAMaskedValue_IsRefusedBeforeAnyCall(string action)
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var clean = await SeedDraftItemAsync(world, "Clean row", state: "draft", source: "ai");
            var masked = await SeedDraftItemAsync(world, "Holds SECRET-VALUE", state: "draft", source: "ai");
            var before = await FootprintAsync(world);
            world.Spy.Masks = text => text.Contains("SECRET-VALUE", StringComparison.Ordinal);

            var refused = await PostAsync(
                world,
                client,
                ActionBody(
                    action,
                    world.Template,
                    ItemIds,
                    [clean, masked],
                    targetLanguage: action == "translate" ? "vi" : null));

            var (path, reason) = Refusal(refused);
            path.ShouldBe("/checklist_item_ids/1");
            reason.ShouldBe("masked_value");
            (await FootprintAsync(world)).ShouldBe(before);
            world.Spy.InvokeCalls.ShouldBe(0);
        });
    }

    [Fact]
    public async Task TargetedAction_ItemIdOfACaseRecord_IsNotProbedForMasking()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var parent = await SeedDraftItemAsync(world, "Parent", state: "active", source: "manual");
            var source = await SeedCaseAsync(world, parent, "Check the total", state: "approved", source: "manual");
            var template = await SeedTestCaseTemplateAsync(world);
            world.Spy.Masks = text => text.Contains("checklist_item_id", StringComparison.Ordinal);

            await QueueAsync(
                world, client, ActionBody("translate", template, CaseIds, [source], targetLanguage: "vi"));
        });
    }

    [Fact]
    public async Task Translate_SourceWithAFormatCharacter_AcceptsAnAnswerWithoutIt()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var source = await SeedDraftItemAsync(
                world, "Open https://shop.example/cart\u200B", state: "active", source: "manual");
            world.Spy.Content = ItemsAnswer("Mở https://shop.example/cart");

            var generation = await RunActionAsync(
                world, client, ActionBody("translate", world.Template, ItemIds, [source], targetLanguage: "vi"));

            (await RunStateAsync(world, generation)).ShouldBe("succeeded ok 500 false false");
        });
    }

    [Fact]
    public async Task Rebuild_MaskedValueInTheParentTitle_DoesNotRefuseTheDraft()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var parent = await SeedDraftItemAsync(world, "Holds SECRET-VALUE", state: "active", source: "manual");
            var draft = await SeedCaseAsync(world, parent, "Check the total", state: "draft", source: "ai");
            var template = await SeedTestCaseTemplateAsync(world);
            world.Spy.Masks = text => text.Contains("SECRET-VALUE", StringComparison.Ordinal);

            await QueueAsync(world, client, ActionBody("rebuild", template, CaseIds, [draft]));
        });
    }
}
