using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>Rebuild targets that change while the provider answers: accepted and concurrent runs.</summary>
public sealed partial class AuthoringGenerationActionTests
{
    [Fact]
    public async Task Rebuild_AcceptedDuringCall_KeepsAcceptedDraftAndAnswersStaleTarget()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var (seedGeneration, draft) = await SeedChecklistDraftAsync(world, client, "Original draft");
            var seedDetail = await DetailAsync(world, client, seedGeneration);
            var generationVersion = seedDetail.Body.GetProperty("version").GetInt32();
            var draftVersion = seedDetail.Body.GetProperty("output_refs")[0].GetProperty("version_no").GetInt32();
            var acceptStatus = HttpStatusCode.ServiceUnavailable;

            world.Spy.Content = ItemsAnswer("Replacement draft");
            world.Spy.OnInvoke = async _ =>
            {
                var accepted = await client.SendAsync(
                    HttpMethod.Post,
                    GenerationUrl(world, seedGeneration) + "/accept",
                    As(world),
                    new
                    {
                        refs = new[]
                        {
                            new { entity_kind = "checklist_item", entity_id = draft, version_no = draftVersion },
                        },
                    },
                    NewKey(),
                    $"\"{generationVersion}\"");
                acceptStatus = accepted.Status;
            };

            var generation = await RunActionAsync(
                world, client, ActionBody("rebuild", world.Template, ItemIds, [draft]));

            acceptStatus.ShouldBe(HttpStatusCode.OK);
            (await GenerationFactsAsync(world, generation)).ShouldBe("failed|error|stale_target|500");
            (await ScalarStringAsync(
                world,
                $"select concat_ws('|', state, (deleted_at is null)::text) from public.checklist_item where id = '{draft:D}'"))
                .ShouldBe("active|true");
            (await CountWhereAsync(
                world,
                "checklist_item",
                $"feature_node_id = '{world.Node:D}' and state = 'draft' and source = 'ai' and deleted_at is null"))
                .ShouldBe(0);
            (await VersionsAsync(world, draft, "delete", "rebuilt")).ShouldBe(0);
            (await VersionsAsync(world, draft, "update")).ShouldBe(1);
        });
    }

    [Fact]
    public async Task Rebuild_TwoConcurrentRunsLeaveOneDraft()
    {
        await WithWorldAsync(async (world, client) =>
        {
            var draft = await SeedDraftItemAsync(world, "Concurrent draft");
            world.Spy.Content = ItemsAnswer("Concurrent rebuilt");
            var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var invocations = 0;
            world.Spy.OnInvoke = _ =>
            {
                if (Interlocked.Increment(ref invocations) == 2)
                {
                    arrived.TrySetResult();
                }

                return arrived.Task.WaitAsync(TimeSpan.FromSeconds(15));
            };

            var body = ActionBody("rebuild", world.Template, ItemIds, [draft]);
            var first = await QueueAsync(world, client, body);
            var second = await QueueAsync(world, client, body);
            (await GenerationsAsync(world)).ShouldBe(2);
            var callsBefore = world.Spy.InvokeCalls;

            await Task.WhenAll(RunHandlerAsync(world, first), RunHandlerAsync(world, second));

            world.Spy.InvokeCalls.ShouldBe(callsBefore + 2);
            var firstState = await RunStateAsync(world, first);
            var secondState = await RunStateAsync(world, second);
            ((firstState == "succeeded ok 500 false false" && secondState == "failed error 500 false false")
                || (firstState == "failed error 500 false false" && secondState == "succeeded ok 500 false false"))
                .ShouldBeTrue();
            var winner = firstState.StartsWith("succeeded", StringComparison.Ordinal) ? first : second;
            var loser = winner == first ? second : first;
            (await GenerationFactsAsync(world, winner)).ShouldBe("succeeded|ok||500");
            (await GenerationFactsAsync(world, loser)).ShouldBe("failed|error|stale_target|500");
            var refs = await OutputRefsAsync(world, client, winner);
            refs.ShouldHaveSingleItem().GetProperty("replaces_entity_id").GetGuid().ShouldBe(draft);
            (await OutputRefsAsync(world, client, loser)).ShouldBeEmpty();
            (await DeletedAsync(world, "checklist_item", draft)).ShouldBeTrue();
            (await CountWhereAsync(
                world,
                "checklist_item",
                $"feature_node_id = '{world.Node:D}' and state = 'draft' and source = 'ai' and deleted_at is null"))
                .ShouldBe(1);
        });
    }
}
