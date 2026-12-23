using System.Net;
using System.Text.Json;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Translate drafts from pinned settings and refuses structural loss.</summary>
public sealed partial class AuthoringGenerationActionTests
{
    private const string ItemSourceTitle =
        "Pay 42 at https://shop.example/cart with {{count}} and \"cart_total\"";

    private const string ItemSourceDescription = "Uses {{count}} items at https://shop.example/cart";

    private const string ItemTranslatedTitle =
        "Thanh toán 42 tại https://shop.example/cart với {{count}} và \"cart_total\"";

    private const string ItemTranslatedDescription =
        "Dùng {{count}} sản phẩm tại https://shop.example/cart";

    [Fact]
    public async Task Translate_TargetFromSettings()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var source = await SeedDraftItemAsync(
                world, ItemSourceTitle, state: "active", source: "manual", description: ItemSourceDescription);
            var sourceBefore = await RowsAsync(world, "checklist_item", source);
            world.Spy.Content = ItemsAnswer((ItemTranslatedTitle, ItemTranslatedDescription, "critical"));
            AuthoringLlmCall? sent = null;
            world.Spy.OnInvoke = request =>
            {
                sent = request;
                return Task.CompletedTask;
            };
            var calls = world.Spy.InvokeCalls;

            var generation = await RunActionAsync(
                world, client, ActionBody("translate", world.Template, ItemIds, [source], targetLanguage: "vi"));

            (await RunStateAsync(world, generation)).ShouldBe("succeeded ok 500 false false");
            world.Spy.InvokeCalls.ShouldBe(calls + 1);
            sent!.Accepts!(world.Spy.Content!).ShouldBeTrue();
            var draftRef = (await OutputRefsAsync(world, client, generation)).ShouldHaveSingleItem();
            draftRef.GetProperty("source_entity_id").GetGuid().ShouldBe(source);
            var draft = draftRef.GetProperty("entity_id").GetGuid();
            draft.ShouldNotBe(source);
            var facts = await ScalarStringAsync(
                world,
                $"select concat_ws('|', title, coalesce(description, ''), priority, state, source, (deleted_at is null)::text, "
                + $"(feature_node_id = '{world.Node:D}')::text) from public.checklist_item where id = '{draft:D}'");
            facts.ShouldBe(
                $"{ItemTranslatedTitle}|{ItemTranslatedDescription}|medium|draft|ai|true|true");
            (await RowsAsync(world, "checklist_item", source)).ShouldBe(sourceBefore);
            (await CountWhereAsync(world, "checklist_item", $"id = '{source:D}' and state = 'active'")).ShouldBe(1);
        });
    }

    [Fact]
    public async Task Translate_CasesFromSettings()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var parent = await SeedDraftItemAsync(world, "Parent", state: "active", source: "manual");
            var steps = """
                {"steps":[{"no":1,"action":"Open https://shop.example/cart","expected":"Total 42"},
                {"no":2,"action":"Click \"cart_total\"","expected":"Ready"}]}
                """;
            var source = await SeedCaseAsync(
                world,
                parent,
                "Pay 42 at https://shop.example/cart",
                priority: "high",
                state: "approved",
                source: "manual",
                description: "Uses {{count}} and \"cart_total\"",
                precondition: "Cart holds 42",
                stepsJson: steps);
            var sourceCode = await ScalarStringAsync(
                world, $"select code from public.manual_test_case where id = '{source:D}'");
            var sourceBefore = await RowsAsync(world, "manual_test_case", source);
            var template = await SeedTestCaseTemplateAsync(world);
            world.Spy.Content = CasesAnswer(Case(
                parent,
                "Thanh toán 42 tại https://shop.example/cart",
                "Giỏ có 42",
                "Dùng {{count}} và \"cart_total\"",
                ("Mở https://shop.example/cart", "Tổng 42"),
                ("Nhấn \"cart_total\"", "Sẵn sàng")));

            var generation = await RunActionAsync(
                world, client, ActionBody("translate", template, CaseIds, [source], targetLanguage: "vi"));

            (await RunStateAsync(world, generation)).ShouldBe("succeeded ok 500 false false");
            var draftRef = (await OutputRefsAsync(world, client, generation)).ShouldHaveSingleItem();
            draftRef.GetProperty("source_entity_id").GetGuid().ShouldBe(source);
            var draft = draftRef.GetProperty("entity_id").GetGuid();
            var facts = await ScalarStringAsync(
                world,
                $"select concat_ws('|', title, coalesce(description, ''), coalesce(precondition, ''), priority, state, source, "
                + $"(checklist_item_id = '{parent:D}')::text, (code <> '{sourceCode}')::text) "
                + $"from public.manual_test_case where id = '{draft:D}'");
            facts.ShouldBe(
                "Thanh toán 42 tại https://shop.example/cart|Dùng {{count}} và \"cart_total\"|Giỏ có 42|high|draft|ai|true|true");
            (await RowsAsync(world, "manual_test_case", source)).ShouldBe(sourceBefore);
        });
    }

    [Fact]
    public async Task Translate_LanguageNotEnabled422()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en");
            var source = await SeedDraftItemAsync(world, "Source", state: "active", source: "manual");
            var before = await FootprintAsync(world);
            var refused = await PostAsync(
                world,
                client,
                ActionBody("translate", world.Template, ItemIds, [source], targetLanguage: "vi"));
            var (path, reason) = Refusal(refused);
            path.ShouldBe("/target_language");
            reason.ShouldBe("language_not_enabled");
            (await FootprintAsync(world)).ShouldBe(before);
            world.Spy.InvokeCalls.ShouldBe(0);
        });
    }

    [Theory]
    [InlineData("lost-step")]
    [InlineData("changed-number")]
    [InlineData("missing-placeholder")]
    [InlineData("changed-url")]
    [InlineData("changed-quoted")]
    public async Task Translate_StructureMismatch_IsSchemaViolationWithZeroTenantCost(string mutation)
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var parent = await SeedDraftItemAsync(world, "Parent", state: "active", source: "manual");
            var steps = """
                {"steps":[{"no":1,"action":"Open https://shop.example/cart","expected":"Total 42"},
                {"no":2,"action":"Click \"cart_total\"","expected":"Ready"}]}
                """;
            var source = await SeedCaseAsync(
                world,
                parent,
                "Pay 42 at https://shop.example/cart",
                state: "approved",
                source: "manual",
                description: "Uses {{count}} and \"cart_total\"",
                precondition: "Cart holds 42",
                stepsJson: steps);
            var template = await SeedTestCaseTemplateAsync(world);
            world.Spy.Content = MutatedAnswer(parent, mutation);
            AuthoringLlmCall? sent = null;
            world.Spy.OnInvoke = request =>
            {
                sent = request;
                world.Spy.FindResult = new AuthoringLlmCallRecord(false, true, 0);
                return Task.CompletedTask;
            };
            var domainBefore = await DomainAsync(world);
            var calls = world.Spy.InvokeCalls;

            var generation = await RunActionAsync(
                world, client, ActionBody("translate", template, CaseIds, [source], targetLanguage: "vi"));

            world.Spy.InvokeCalls.ShouldBe(calls + 1);
            (await GenerationFactsAsync(world, generation)).ShouldBe("failed|llm_schema_violation|llm_schema_violation|0");
            (await RunStateAsync(world, generation)).ShouldBe("failed llm_schema_violation 0 false false");
            (await DomainAsync(world)).ShouldBe(domainBefore);

            // The gateway must refuse this answer before it settles, so the job hands it the same judgement.
            sent!.Accepts!(world.Spy.Content!).ShouldBeFalse();
        });
    }

    private static string MutatedAnswer(Guid parent, string mutation)
    {
        var title = "Thanh toán 42 tại https://shop.example/cart";
        var description = "Dùng {{count}} và \"cart_total\"";
        var precondition = "Giỏ có 42";
        var first = ("Mở https://shop.example/cart", "Tổng 42");
        var second = ("Nhấn \"cart_total\"", "Sẵn sàng");
        return mutation switch
        {
            "lost-step" => CasesAnswer(Case(parent, title, precondition, description, first)),
            "changed-number" => CasesAnswer(Case(
                parent, "Thanh toán 43 tại https://shop.example/cart", precondition, description, first, second)),
            "missing-placeholder" => CasesAnswer(Case(
                parent, title, precondition, "Dùng sản phẩm và \"cart_total\"", first, second)),
            "changed-url" => CasesAnswer(Case(
                parent, "Thanh toán 42 tại https://shop.example/checkout", precondition, description, first, second)),
            "changed-quoted" => CasesAnswer(Case(
                parent, title, precondition, "Dùng {{count}} và \"cart_sum\"", first, second)),
            _ => throw new ArgumentOutOfRangeException(nameof(mutation)),
        };
    }

    private Task<string> DomainAsync(World world) =>
        ScalarStringAsync(
            world,
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"""
                select concat_ws('|',
                  (select count(*) from public.authoring_version where org_id = '{world.Org:D}'),
                  (select coalesce(string_agg(i::text, '~' order by i.id), '') from public.checklist_item i where i.org_id = '{world.Org:D}'),
                  (select coalesce(string_agg(c::text, '~' order by c.id), '') from public.manual_test_case c where c.org_id = '{world.Org:D}'),
                  (select count(*) from public.authoring_generation_cache where org_id = '{world.Org:D}'))
                """));
}
