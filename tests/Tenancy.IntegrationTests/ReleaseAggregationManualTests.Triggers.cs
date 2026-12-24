// What wakes the manual release decision: the release activation event and the policy activation sweep, delivered
// from the rows their own writers stored.
using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Application.Releases;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class ReleaseAggregationManualTests
{
    [Fact]
    public async Task ActivatedRelease_NoRuns_Inconclusive_EndToEnd()
    {
        await using var world = await StartAsync();
        await InsertPolicyAsync(world, """{"release_evidence":"manual"}""", active: true, fill: 'b');
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "manual-empty", "active", ("web", 'a'));

        await DeliverOutboxAsync(world, ReleaseActivatedContract.OutboxTaskType);

        var answer = await GetDecisionAsync(world, release);
        answer.GetProperty("status").GetString().ShouldBe("aggregated");
        answer.GetProperty("decision").GetString().ShouldBe("INCONCLUSIVE");
        answer.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).ShouldContain("manual_evidence_missing");
        answer.GetProperty("manual_inputs").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task AutomatedPolicy_ActivationWritesNothing()
    {
        await using var world = await StartAsync();
        await InsertPolicyAsync(world, "{}", active: true, fill: 'c');
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "auto-activation", "active", ("web", 'a'));

        await DeliverOutboxAsync(world, ReleaseActivatedContract.OutboxTaskType);

        (await DecisionCountAsync(world, release)).ShouldBe(0);
        (await GetDecisionAsync(world, release)).GetProperty("status").GetString().ShouldBe("pending");
    }

    [Fact]
    public async Task PolicyActivation_SweepsTheActiveReleases_ThroughTheQueue()
    {
        await using var world = await StartAsync();
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "swept", "active", ("web", 'a'));
        var automated = await InsertPolicyAsync(world, "{}", active: false, fill: '7');
        var manual = await InsertPolicyAsync(world, """{"release_evidence":"manual"}""", active: false, fill: '8');
        await ActivatePolicyAsync(world, automated);
        (await OutboxCountAsync(world, ReleaseAggregateContract.ManualSweepTaskType)).ShouldBe(0);

        await ActivatePolicyAsync(world, manual);
        await ActivatePolicyAsync(world, manual);
        await DeliverOutboxAsync(world, ReleaseAggregateContract.ManualSweepTaskType);
        await DeliverOutboxAsync(world, ReleaseAggregateContract.ManualSweepTaskType);

        (await OutboxCountAsync(world, ReleaseAggregateContract.ManualSweepTaskType)).ShouldBe(1);
        (await QueuedCountAsync(world, ReleaseAggregateContract.ActivatedTaskType)).ShouldBe(1);
        await RunQueuedAsync(world, ReleaseAggregateContract.ActivatedTaskType);
        var answer = await GetDecisionAsync(world, release);
        answer.GetProperty("decision").GetString().ShouldBe("INCONCLUSIVE");
        answer.GetProperty("policy_revision_id").GetGuid().ShouldBe(manual);
    }

    [Fact]
    public async Task PolicySweep_PastOnePage_QueuesEveryReleaseOnce()
    {
        await using var world = await StartAsync();
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "bulk-000", "active", ("web", 'a'));
        await _fixture.ExecuteAsync(world.Database, $"""
            insert into public.release (id, org_id, project_id, name, state, created_by)
            select gen_random_uuid(), org_id, project_id, 'bulk-' || g, 'active', created_by
              from public.release, generate_series(1, 100) g
             where org_id = '{world.Org:D}' and id = '{release:D}'
            """);
        var manual = await InsertPolicyAsync(world, """{"release_evidence":"manual"}""", active: false, fill: '9');
        await ActivatePolicyAsync(world, manual);

        await DeliverOutboxAsync(world, ReleaseAggregateContract.ManualSweepTaskType);

        (await QueuedCountAsync(world, ReleaseAggregateContract.ActivatedTaskType)).ShouldBe(100);
        (await QueuedCountAsync(world, ReleaseAggregateContract.ManualSweepTaskType)).ShouldBe(1);

        await RunQueuedAsync(world, ReleaseAggregateContract.ManualSweepTaskType);
        await RunQueuedAsync(world, ReleaseAggregateContract.ManualSweepTaskType);

        (await QueuedCountAsync(world, ReleaseAggregateContract.ActivatedTaskType)).ShouldBe(101);
        (await QueuedCountAsync(world, ReleaseAggregateContract.ManualSweepTaskType)).ShouldBe(1);
    }

    private static async Task ActivatePolicyAsync(RunCreationTests.World world, Guid revision)
    {
        var activated = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project}/policy-activation",
            world.Admin,
            new { policy_revision_id = revision },
            NewKey());
        activated.Status.ShouldBe(HttpStatusCode.OK, activated.ErrorMessage);
    }

    private async Task DeliverOutboxAsync(RunCreationTests.World world, string sourceTaskType)
    {
        var delivery = world.Api.Services.GetServices<OutboxSubscription>()
            .SingleOrDefault(s => s.SourceTaskType == sourceTaskType)?.DeliveryTaskType ?? sourceTaskType;
        await InvokeAllAsync(world, delivery, $"""
            select payload::text from public.outbox where org_id = '{world.Org:D}' and task_type = '{sourceTaskType}'
            """);
    }

    private Task RunQueuedAsync(RunCreationTests.World world, string taskType) =>
        InvokeAllAsync(world, taskType, $"""
            select payload::text from public.task where org_id = '{world.Org:D}' and task_type = '{taskType}'
            """);

    private async Task InvokeAllAsync(RunCreationTests.World world, string taskType, string payloadQuery)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        world.Api.Services.GetRequiredService<ITaskHandlerRegistry>().TryGet(taskType, out var handler).ShouldBeTrue();
        var payloads = await _fixture.ColumnAsync<string>(world.Database, payloadQuery);
        payloads.ShouldNotBeEmpty();
        foreach (var payload in payloads)
        {
            await using var scope = await OpenScopeAsync(world, cancellationToken);
            await handler!.InvokeAsync(payload, scope, cancellationToken);
            await scope.CommitAsync(cancellationToken);
        }
    }

    private Task<long> OutboxCountAsync(RunCreationTests.World world, string taskType) =>
        _fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.outbox where org_id = '{world.Org:D}' and task_type = '{taskType}'");

    private Task<long> QueuedCountAsync(RunCreationTests.World world, string taskType) =>
        _fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.task where org_id = '{world.Org:D}' and task_type = '{taskType}'");
}
