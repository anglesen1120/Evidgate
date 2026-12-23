using System.Net;
using System.Text.Json;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>Action idempotency, cost accounting, rebuild estimates and the kill switch during a call.</summary>
public sealed partial class AuthoringGenerationActionTests
{
    [Theory]
    [InlineData("rebuild")]
    [InlineData("translate")]
    public async Task ReplayReturnsOriginal(string action)
    {
        await WithWorldAsync(async (world, client) =>
        {
            if (action == "translate")
            {
                await SeedLanguagesAsync(world, "en", "vi");
            }

            var (_, draft) = await SeedChecklistDraftAsync(world, client, "Original draft");
            world.Spy.Content = ItemsAnswer("Action answer");
            var body = action == "rebuild"
                ? ActionBody("rebuild", world.Template, ItemIds, [draft])
                : ActionBody("translate", world.Template, ItemIds, [draft], targetLanguage: "vi");
            var changed = action == "rebuild"
                ? ActionBody("rebuild", world.Template, ItemIds, [draft], confirmEdited: true)
                : ActionBody("translate", world.Template, ItemIds, [draft], targetLanguage: "en");
            var key = NewKey();
            var generations = await GenerationsAsync(world);
            var outbox = await OutboxAsync(world);
            var calls = world.Spy.InvokeCalls;

            var first = await PostAsync(world, client, body, key);
            first.Status.ShouldBe(HttpStatusCode.Accepted, first.ErrorMessage);
            var id = first.Id("generation_id");

            var replay = await PostAsync(world, client, body, key);
            replay.Status.ShouldBe(HttpStatusCode.Accepted);
            replay.Id("generation_id").ShouldBe(id);
            (await GenerationsAsync(world)).ShouldBe(generations + 1);
            (await OutboxAsync(world)).ShouldBe(outbox + 1);
            world.Spy.InvokeCalls.ShouldBe(calls);

            var conflict = await PostAsync(world, client, changed, key);
            conflict.Status.ShouldBe(HttpStatusCode.Conflict);
            conflict.ErrorCode.ShouldBe("idempotency_conflict");
            (await GenerationsAsync(world)).ShouldBe(generations + 1);
            (await OutboxAsync(world)).ShouldBe(outbox + 1);

            await RunHandlerAsync(world, id);
            (await RunStateAsync(world, id)).ShouldBe("succeeded ok 500 false false");
            world.Spy.InvokeCalls.ShouldBe(calls + 1);
            (await OutputRefsAsync(world, client, id)).ShouldHaveSingleItem();
        });
    }

    [Fact]
    public async Task Costs_RecordedOnceAndVisibleInUsageByAction()
    {
        await WithWorldAsync(async (world, client) =>
        {
            await SeedLanguagesAsync(world, "en", "vi");
            await SeedCreditAccountAsync(world);
            var (_, draft) = await SeedChecklistDraftAsync(world, client, "Billing draft");

            world.Spy.CostMicro = 611;
            world.Spy.Content = ItemsAnswer("Rebuilt billing draft");
            var rebuild = await RunActionAsync(
                world, client, ActionBody("rebuild", world.Template, ItemIds, [draft]));
            (await GenerationFactsAsync(world, rebuild)).ShouldBe("succeeded|ok||611");
            var replacement = (await OutputRefsAsync(world, client, rebuild))
                .ShouldHaveSingleItem().GetProperty("entity_id").GetGuid();

            world.Spy.CostMicro = 733;
            world.Spy.Content = ItemsAnswer("Bản dịch");
            var translate = await RunActionAsync(
                world,
                client,
                ActionBody("translate", world.Template, ItemIds, [replacement], targetLanguage: "vi"));
            (await GenerationFactsAsync(world, translate)).ShouldBe("succeeded|ok||733");

            var actions = await GetUsageByActionAsync(world, client);
            var rebuilt = UsageOf(actions, "rebuild");
            rebuilt.GetProperty("calls").GetInt64().ShouldBe(1);
            rebuilt.GetProperty("credits_micro").GetInt64().ShouldBe(611);
            var translated = UsageOf(actions, "translate");
            translated.GetProperty("calls").GetInt64().ShouldBe(1);
            translated.GetProperty("credits_micro").GetInt64().ShouldBe(733);
            (await CacheRowsAsync(world, "rebuild")).ShouldBe(1);
        });
    }

    [Fact]
    public async Task Estimate_RebuildAlwaysMissesCacheAfterIdenticalRun()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var (_, draft) = await SeedChecklistDraftAsync(world, client, "Estimate draft");
            var original = await ScalarStringAsync(
                world, $"select to_jsonb(i)::text from public.checklist_item i where i.id = '{draft:D}'");
            world.Spy.Content = ItemsAnswer("Estimate rebuilt");
            var body = ActionBody("rebuild", world.Template, ItemIds, [draft]);

            var before = await EstimateAsync(world, client, body);
            before.Status.ShouldBe(HttpStatusCode.OK, before.ErrorMessage);
            before.Body.GetProperty("cache_hit").GetBoolean().ShouldBeFalse();

            var run = await RunActionAsync(world, client, body);
            (await RunStateAsync(world, run)).ShouldBe("succeeded ok 500 false false");
            (await CacheRowsAsync(world, "rebuild")).ShouldBe(1);
            var replacement = (await OutputRefsAsync(world, client, run))
                .ShouldHaveSingleItem().GetProperty("entity_id").GetGuid();
            await RestoreItemsAsync(world, draft, replacement, original);

            var after = await EstimateAsync(world, client, body);
            after.Status.ShouldBe(HttpStatusCode.OK, after.ErrorMessage);
            after.Body.GetProperty("cache_hit").GetBoolean().ShouldBeFalse();
            after.Body.GetProperty("credit_cost_micro").GetInt64().ShouldBeGreaterThan(0);
        });
    }

    [Fact]
    public async Task Run_KillSwitchSwitchedOffDuringCall_BlocksWithZeroTenantCost()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var draft = await SeedDraftItemAsync(world, "Original draft");
            world.Spy.Content = ItemsAnswer("Replacement draft");
            world.Spy.OnInvoke = _ =>
            {
                world.Spy.Access = AuthoringLlmRefusal.KillSwitch;
                // The gateway's settlement records zero when the platform bears a switched-off answer.
                world.Spy.FindResult = new AuthoringLlmCallRecord(false, true, 0);
                return Task.CompletedTask;
            };
            var before = await RowsAsync(world, "checklist_item", draft);
            var domainBefore = await DomainAsync(world);

            var generation = await RunActionAsync(
                world, client, ActionBody("rebuild", world.Template, ItemIds, [draft]));

            (await GenerationFactsAsync(world, generation)).ShouldBe(
                "blocked|blocked_kill_switch|healing_unavailable|0");
            (await RunStateAsync(world, generation)).ShouldBe("blocked blocked_kill_switch 0 false false");
            (await DomainAsync(world)).ShouldBe(domainBefore);
            (await RowsAsync(world, "checklist_item", draft)).ShouldBe(before);
            (await OutputRefsAsync(world, client, generation)).ShouldBeEmpty();
            world.Spy.InvokeCalls.ShouldBe(1);
        });
    }

    private static Task<ApiAnswer> UsageAsync(World world, HttpClient client) =>
        client.SendAsync(HttpMethod.Get, $"/v1/orgs/{world.Org:D}/ai-credit", As(world));
}
