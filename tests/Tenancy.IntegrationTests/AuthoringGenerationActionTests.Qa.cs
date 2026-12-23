using System.Net;
using System.Text.Json;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>QA boundaries of the rebuild and translate actions: refusals, staleness, structure and idempotency.</summary>
[Trait("Category", "Docker")]
public sealed partial class AuthoringGenerationActionTests
{
    [Theory]
    [InlineData("checklist_item")]
    [InlineData("manual_test_case")]
    public async Task Rebuild_DuplicateTargetIsRefused(string kind)
    {
        await WithWorldAsync(async (world, client) =>
        {
            var isItem = kind == "checklist_item";
            var list = isItem ? ItemIds : CaseIds;
            var parent = isItem ? Guid.Empty : await SeedItemAsync(world, "Parent item");
            var target = isItem
                ? await SeedDraftItemAsync(world, "Draft")
                : await SeedCaseAsync(world, parent, "Draft case");
            var template = isItem ? world.Template : await SeedTestCaseTemplateAsync(world);
            var before = await FootprintAsync(world);

            var refused = await PostAsync(
                world, client, ActionBody("rebuild", template, list, [target, target]));

            var (path, reason) = Refusal(refused);
            path.ShouldBe($"/{list}");
            reason.ShouldBe("duplicate");
            (await FootprintAsync(world)).ShouldBe(before);
            world.Spy.InvokeCalls.ShouldBe(0);
        });
    }

    [Fact]
    public async Task Rebuild_RefusesEmptyTargetsFeatureNodeMismatchAndForeignMember()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var draft = await SeedDraftItemAsync(world, "Draft");
            var before = await FootprintAsync(world);

            var (emptyPath, emptyReason) = Refusal(await PostAsync(
                world, client, ActionBody("rebuild", world.Template, ItemIds, [])));
            emptyPath.ShouldBe($"/{ItemIds}");
            emptyReason.ShouldBe("required");

            var (nodePath, nodeReason) = Refusal(await PostAsync(
                world,
                client,
                new Dictionary<string, object?>
                {
                    ["action"] = "rebuild",
                    [ItemIds] = new[] { draft },
                    ["feature_node_id"] = Guid.CreateVersion7(),
                    ["role_profile_ref"] = new { profile_id = world.Template, version_no = 1, source = "seed" },
                }));
            nodePath.ShouldBe("/feature_node_id");
            nodeReason.ShouldBe("feature_node_mismatch");

            var (languagePath, languageReason) = Refusal(await PostAsync(
                world, client, ActionBody("rebuild", world.Template, ItemIds, [draft], targetLanguage: "vi")));
            languagePath.ShouldBe("/target_language");
            languageReason.ShouldBe("not_supported");

            (await FootprintAsync(world)).ShouldBe(before);
            world.Spy.InvokeCalls.ShouldBe(0);
        });
    }

    [Fact]
    public async Task Rebuild_RefusesCaseUnderRetiredItem()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var parent = await SeedDraftItemAsync(world, "Retired item", state: "retired", source: "manual");
            var target = await SeedCaseAsync(world, parent, "Case under retired item");
            var template = await SeedTestCaseTemplateAsync(world);
            var before = await FootprintAsync(world);

            var refused = await PostAsync(
                world, client, ActionBody("rebuild", template, CaseIds, [target]));

            var (path, reason) = Refusal(refused);
            path.ShouldBe("/manual_case_ids/0");
            reason.ShouldBe("checklist_item_retired");
            (await FootprintAsync(world)).ShouldBe(before);
            world.Spy.InvokeCalls.ShouldBe(0);
        });
    }

    [Theory]
    [InlineData("checklist_item", "missing")]
    [InlineData("checklist_item", "deleted")]
    [InlineData("checklist_item", "other_project")]
    [InlineData("manual_test_case", "missing")]
    [InlineData("manual_test_case", "deleted")]
    [InlineData("manual_test_case", "other_project")]
    public async Task Translate_RefusesMissingDeletedAndForeignTargets(string kind, string state)
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var isItem = kind == "checklist_item";
            var list = isItem ? ItemIds : CaseIds;
            var template = isItem ? world.Template : await SeedTestCaseTemplateAsync(world);
            Guid target;
            if (state == "missing")
            {
                target = Guid.CreateVersion7();
            }
            else
            {
                var (project, node) = state == "other_project"
                    ? await SeedOtherProjectAsync(world)
                    : (world.Project, world.Node);
                if (isItem)
                {
                    target = await SeedDraftItemAsync(
                        world, "Source", state: "active", source: "manual",
                        project: project, node: node, deleted: state == "deleted");
                }
                else
                {
                    var parent = await SeedDraftItemAsync(
                        world, "Parent", state: "active", source: "manual", project: project, node: node);
                    target = await SeedCaseAsync(
                        world, parent, "Source case", state: "approved", source: "manual",
                        project: project, deleted: state == "deleted");
                }
            }

            var before = await FootprintAsync(world);
            var refused = await PostAsync(
                world, client, ActionBody("translate", template, list, [target], targetLanguage: "vi"));

            var (path, reason) = Refusal(refused);
            path.ShouldBe($"/{list}/0");
            reason.ShouldBe(isItem ? "checklist_item_not_found" : "manual_case_not_found");
            (await FootprintAsync(world)).ShouldBe(before);
            world.Spy.InvokeCalls.ShouldBe(0);
        });
    }

    [Fact]
    public async Task Translate_RefusesCaseUnderRetiredItemMissingLanguageAndUnsupportedMember()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var parent = await SeedDraftItemAsync(world, "Retired item", state: "retired", source: "manual");
            var target = await SeedCaseAsync(world, parent, "Case under retired item");
            var template = await SeedTestCaseTemplateAsync(world);
            var source = await SeedDraftItemAsync(world, "Source item", state: "active", source: "manual");
            var before = await FootprintAsync(world);

            var (retiredPath, retiredReason) = Refusal(await PostAsync(
                world, client, ActionBody("translate", template, CaseIds, [target], targetLanguage: "vi")));
            retiredPath.ShouldBe("/manual_case_ids/0");
            retiredReason.ShouldBe("checklist_item_retired");

            var (languagePath, languageReason) = Refusal(await PostAsync(
                world, client, ActionBody("translate", world.Template, ItemIds, [source])));
            languagePath.ShouldBe("/target_language");
            languageReason.ShouldBe("required");

            var (confirmPath, confirmReason) = Refusal(await PostAsync(
                world,
                client,
                ActionBody("translate", world.Template, ItemIds, [source], targetLanguage: "vi", confirmEdited: true)));
            confirmPath.ShouldBe("/confirm_edited");
            confirmReason.ShouldBe("not_supported");

            (await FootprintAsync(world)).ShouldBe(before);
            world.Spy.InvokeCalls.ShouldBe(0);
        });
    }

    [Fact]
    public async Task Rebuild_TenTargetsReplacesEachInOneBatch()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var drafts = new Guid[10];
            for (var index = 0; index < drafts.Length; index++)
            {
                drafts[index] = await SeedDraftItemAsync(world, $"Draft {index}");
            }

            var targets = Ordered(drafts);
            world.Spy.Content = ItemsAnswer([.. Enumerable.Range(0, 10).Select(index => $"Rebuilt {index}")]);
            var calls = world.Spy.InvokeCalls;

            var generation = await RunActionAsync(
                world, client, ActionBody("rebuild", world.Template, ItemIds, targets));

            (await RunStateAsync(world, generation)).ShouldBe("succeeded ok 500 false false");
            world.Spy.InvokeCalls.ShouldBe(calls + 1);
            var refs = await OutputRefsAsync(world, client, generation);
            refs.Length.ShouldBe(10);
            for (var index = 0; index < targets.Length; index++)
            {
                refs[index].GetProperty("replaces_entity_id").GetGuid().ShouldBe(targets[index]);
                (await DeletedAsync(world, "checklist_item", targets[index])).ShouldBeTrue();
                (await VersionsAsync(world, targets[index], "delete", "rebuilt")).ShouldBe(1);
            }

            var oldIds = string.Join(',', targets.Select(id => $"'{id:D}'"));
            var newIds = string.Join(',', refs.Select(refItem => $"'{refItem.GetProperty("entity_id").GetGuid():D}'"));
            var batch = await ScalarStringAsync(
                world,
                $"select batch_id::text from public.authoring_version where org_id = '{world.Org:D}' "
                + $"and entity_id = '{targets[0]:D}' and change_kind = 'delete'");
            var outside = await CountAsync(
                world,
                $"select count(*)::int from public.authoring_version where org_id = '{world.Org:D}' "
                + $"and (entity_id in ({oldIds}) and change_kind = 'delete' or entity_id in ({newIds})) "
                + $"and batch_id <> '{batch}'");
            outside.ShouldBe(0, "one writer batch holds the ten removals and the ten replacements");
            (await CountWhereAsync(
                world,
                "checklist_item",
                $"feature_node_id = '{world.Node:D}' and state = 'draft' and source = 'ai' and deleted_at is null"))
                .ShouldBe(10);
        });
    }

    [Fact]
    public async Task Rebuild_EditedDuringProviderAnswer_IsStaleTargetAndTenantPays()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var draft = await SeedDraftItemAsync(world, "Original draft");
            world.Spy.Content = ItemsAnswer("Replacement draft");
            world.Spy.OnInvoke = async _ => await EditItemAsync(world, client, draft, "Edited during call");

            var generation = await RunActionAsync(
                world, client, ActionBody("rebuild", world.Template, ItemIds, [draft]));

            (await GenerationFactsAsync(world, generation)).ShouldBe("failed|error|stale_target|500");
            (await RunStateAsync(world, generation)).ShouldBe("failed error 500 false false");
            (await ScalarStringAsync(
                world,
                $"select concat_ws('|', title, state, (deleted_at is null)::text) from public.checklist_item where id = '{draft:D}'"))
                .ShouldBe("Edited during call|draft|true");
            (await VersionsAsync(world, draft, "delete", "rebuilt")).ShouldBe(0);
            (await CountWhereAsync(world, "checklist_item", $"feature_node_id = '{world.Node:D}' and deleted_at is null"))
                .ShouldBe(1);
            (await OutputRefsAsync(world, client, generation)).ShouldBeEmpty();
        });
    }

    [Fact]
    public async Task Translate_EditedSourceDuringCall_IsStaleTargetAndWritesNothing()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var source = await SeedDraftItemAsync(world, "Source draft");
            world.Spy.Content = ItemsAnswer("Bản dịch");
            world.Spy.OnInvoke = async _ => await EditItemAsync(world, client, source, "Edited during call");

            var generation = await RunActionAsync(
                world, client, ActionBody("translate", world.Template, ItemIds, [source], targetLanguage: "vi"));

            (await GenerationFactsAsync(world, generation)).ShouldBe("failed|error|stale_target|500");
            (await ScalarStringAsync(
                world,
                $"select concat_ws('|', title, state, (deleted_at is null)::text) from public.checklist_item where id = '{source:D}'"))
                .ShouldBe("Edited during call|draft|true");
            (await CountWhereAsync(world, "checklist_item", $"feature_node_id = '{world.Node:D}' and deleted_at is null"))
                .ShouldBe(1);
            (await OutputRefsAsync(world, client, generation)).ShouldBeEmpty();
        });
    }

    [Fact]
    public async Task Translate_SendsTargetLanguageAndKeepsAbsentDescription()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var source = await SeedDraftItemAsync(
                world, "Pay 42 at https://shop.example/cart", state: "active", source: "manual");
            var sourceBefore = await RowsAsync(world, "checklist_item", source);
            AuthoringLlmCall? sent = null;
            world.Spy.OnInvoke = request =>
            {
                sent = request;
                return Task.CompletedTask;
            };
            world.Spy.Content = ItemsAnswer("Thanh toán 42 tại https://shop.example/cart");

            var generation = await RunActionAsync(
                world, client, ActionBody("translate", world.Template, ItemIds, [source], targetLanguage: "vi"));

            (await RunStateAsync(world, generation)).ShouldBe("succeeded ok 500 false false");
            sent.ShouldNotBeNull();
            sent!.Inputs.ShouldContain(input => input.SourceId == "target_language" && input.Text == "vi");
            sent.Instructions.Contains("Translate into the language", StringComparison.Ordinal).ShouldBeTrue();
            var draft = (await OutputRefsAsync(world, client, generation)).ShouldHaveSingleItem()
                .GetProperty("entity_id").GetGuid();
            (await ScalarStringAsync(
                world,
                $"select concat_ws('|', title, coalesce(description, '<none>'), state, source, (deleted_at is null)::text) "
                + $"from public.checklist_item where id = '{draft:D}'"))
                .ShouldBe("Thanh toán 42 tại https://shop.example/cart|<none>|draft|ai|true");
            (await RowsAsync(world, "checklist_item", source)).ShouldBe(sourceBefore);
        });
    }

    [Fact]
    public async Task Translate_RetiredItemIsStillTranslated()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var source = await SeedDraftItemAsync(world, "Pay 42", state: "retired", source: "manual");
            world.Spy.Content = ItemsAnswer("Thanh toán 42");

            var generation = await RunActionAsync(
                world, client, ActionBody("translate", world.Template, ItemIds, [source], targetLanguage: "vi"));

            (await RunStateAsync(world, generation)).ShouldBe("succeeded ok 500 false false");
            var draft = (await OutputRefsAsync(world, client, generation)).ShouldHaveSingleItem()
                .GetProperty("entity_id").GetGuid();
            (await LiveDraftAsync(world, "checklist_item", draft, "feature_node_id", world.Node)).ShouldBeTrue();
            (await ScalarStringAsync(
                world, $"select state from public.checklist_item where id = '{source:D}'")).ShouldBe("retired");
        });
    }

    [Theory]
    [InlineData("changed-number")]
    [InlineData("missing-placeholder")]
    [InlineData("added-description")]
    public async Task Translate_ItemStructureMismatch_IsSchemaViolationWithZeroTenantCost(string mutation)
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var source = await SeedDraftItemAsync(
                world,
                "Pay 42 at https://shop.example/cart with {{count}}",
                state: "active",
                source: "manual",
                description: mutation == "added-description" ? null : "Uses {{count}} items");
            world.Spy.Content = mutation switch
            {
                "changed-number" => ItemsAnswer((
                    "Pay 43 at https://shop.example/cart with {{count}}", "Uses {{count}} items", "medium")),
                "missing-placeholder" => ItemsAnswer((
                    "Pay 42 at https://shop.example/cart with {{count}}", "Uses items", "medium")),
                _ => ItemsAnswer((
                    "Pay 42 at https://shop.example/cart với {{count}}", "Thêm mô tả", "medium")),
            };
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
                world, client, ActionBody("translate", world.Template, ItemIds, [source], targetLanguage: "vi"));

            world.Spy.InvokeCalls.ShouldBe(calls + 1);
            (await GenerationFactsAsync(world, generation)).ShouldBe("failed|llm_schema_violation|llm_schema_violation|0");
            (await DomainAsync(world)).ShouldBe(domainBefore);
            sent!.Accepts!(world.Spy.Content!).ShouldBeFalse();
        });
    }

    [Fact]
    public async Task Translate_InventedExpectedValue_IsRefusedAndEmptyStaysEmpty()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            var parent = await SeedDraftItemAsync(world, "Parent item", state: "active", source: "manual");
            var steps = """{"steps":[{"no":1,"action":"Open https://shop.example/cart","expected":""}]}""";
            var source = await SeedCaseAsync(
                world,
                parent,
                "Pay 42 at https://shop.example/cart",
                state: "approved",
                source: "manual",
                stepsJson: steps);
            var template = await SeedTestCaseTemplateAsync(world);
            world.Spy.Content = CasesAnswer(Case(
                parent, "Thanh toán 42 tại https://shop.example/cart", ("Mở https://shop.example/cart", "Tổng 42")));
            world.Spy.OnInvoke = _ =>
            {
                world.Spy.FindResult = new AuthoringLlmCallRecord(false, true, 0);
                return Task.CompletedTask;
            };
            var domainBefore = await DomainAsync(world);

            var refused = await RunActionAsync(
                world, client, ActionBody("translate", template, CaseIds, [source], targetLanguage: "vi"));

            (await GenerationFactsAsync(world, refused)).ShouldBe("failed|llm_schema_violation|llm_schema_violation|0");
            (await DomainAsync(world)).ShouldBe(domainBefore);

            world.Spy.OnInvoke = null;
            world.Spy.FindResult = null;
            world.Spy.Content = CasesAnswer(Case(
                parent, "Thanh toán 42 tại https://shop.example/cart", ("Mở https://shop.example/cart", "")));
            var accepted = await RunActionAsync(
                world, client, ActionBody("translate", template, CaseIds, [source], targetLanguage: "vi"));

            (await RunStateAsync(world, accepted)).ShouldBe("succeeded ok 500 false false");
            var draft = (await OutputRefsAsync(world, client, accepted)).ShouldHaveSingleItem()
                .GetProperty("entity_id").GetGuid();
            (await ScalarStringAsync(
                world,
                $"select concat_ws('|', (steps #>> '{{steps,0,expected}}'), (steps #>> '{{steps,0,action}}'), "
                + $"jsonb_array_length(steps -> 'steps')::text) from public.manual_test_case where id = '{draft:D}'"))
                .ShouldBe("|Mở https://shop.example/cart|1");
        });
    }

    [Fact]
    public async Task Replay_AfterRunAndWithReorderedIdsReturnsOriginalWithoutSecondCall()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var first = await SeedDraftItemAsync(world, "First draft");
            var second = await SeedDraftItemAsync(world, "Second draft");
            var targets = Ordered(first, second);
            world.Spy.Content = ItemsAnswer("Rebuilt first", "Rebuilt second");
            var key = NewKey();
            var created = await PostAsync(
                world, client, ActionBody("rebuild", world.Template, ItemIds, targets), key);
            created.Status.ShouldBe(HttpStatusCode.Accepted, created.ErrorMessage);
            var id = created.Id("generation_id");
            await RunHandlerAsync(world, id);
            (await RunStateAsync(world, id)).ShouldBe("succeeded ok 500 false false");
            var generations = await GenerationsAsync(world);
            var outbox = await OutboxAsync(world);
            var calls = world.Spy.InvokeCalls;

            var replay = await PostAsync(
                world, client, ActionBody("rebuild", world.Template, ItemIds, [targets[1], targets[0]]), key);

            replay.Status.ShouldBe(HttpStatusCode.Accepted, replay.ErrorMessage);
            replay.Id("generation_id").ShouldBe(id);
            replay.Text("state").ShouldBe("succeeded");
            (await GenerationsAsync(world)).ShouldBe(generations);
            (await OutboxAsync(world)).ShouldBe(outbox);
            world.Spy.InvokeCalls.ShouldBe(calls);
        });
    }

    [Fact]
    public async Task Rebuild_TwoTargetsCostRecordedOnceInUsageByAction()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedCreditAccountAsync(world);
            var first = await SeedDraftItemAsync(world, "First draft");
            var second = await SeedDraftItemAsync(world, "Second draft");
            world.Spy.CostMicro = 611;
            world.Spy.Content = ItemsAnswer("Rebuilt first", "Rebuilt second");

            var generation = await RunActionAsync(
                world, client, ActionBody("rebuild", world.Template, ItemIds, Ordered(first, second)));

            (await GenerationFactsAsync(world, generation)).ShouldBe("succeeded|ok||611");
            (await CountAsync(
                world,
                $"select count(*)::int from public.healing_llm_call where org_id = '{world.Org:D}'"))
                .ShouldBe(1);
            var usage = UsageOf(await GetUsageByActionAsync(world, client), "rebuild");
            usage.GetProperty("calls").GetInt64().ShouldBe(1);
            usage.GetProperty("credits_micro").GetInt64().ShouldBe(611);
        });
    }
}
