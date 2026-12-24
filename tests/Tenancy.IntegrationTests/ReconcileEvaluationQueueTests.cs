using System.Diagnostics;
using System.Net;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Evidgate.Modules.Policy.Application.Evaluation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ReconcileRunTests
{
    [Theory]
    [InlineData("queued")]
    [InlineData("running")]
    public async Task Frozen_Evaluation_ForcedDeadlineClose_QueuesOneEvaluation(string initialState)
    {
        // The consumer claims any due row of the database, so this case owns one.
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(database: owned.Name);
        await SeedPinnedPolicyAsync(world, world.RunId, "trace");
        await SetRunStateAsync(world, world.RunId, initialState);
        await PassCollectionDeadlineAsync(world, world.RunId);
        var task = await world.Host.Services.GetRequiredService<ITaskQueueWriter>().EnqueueAsync(
            new TaskEnqueue
            {
                Queue = DefaultQueue,
                TaskType = RunReconcileContract.OutboxTaskType,
                PayloadJson = RunReconcileContract.DeadlinePayloadJson(world.RunId),
                IdempotencyKey = RunReconcileContract.DeadlineIdempotencyKey(world.RunId),
                OrgId = world.Org,
            }, Token);
        task.ShouldNotBeNull();
        (await world.Host.Services.GetRequiredService<TaskConsumer>().PollOnceAsync(DefaultQueue, Token)).ShouldBe(1);
        (await StateAsync(world, world.RunId)).ShouldBe("incomplete");
        (await RevisionCountAsync(world)).ShouldBe(1);
        (await FrozenEventRowsOfRunAsync(world, world.RunId)).ShouldBe(1);

        await DispatchFrozenEvaluationsAsync(world, expectedDone: 1);

        (await FrozenEvaluationTaskCountAsync(world)).ShouldBe(1);
        (await EvaluationRowsAsync(world)).ShouldBe(1);
        (await world.ScalarAsync<string>(
            $"select decision from public.evaluation where org_id = '{world.Org:D}' and run_id = '{world.RunId:D}'"))
            .ShouldBe("INCONCLUSIVE");
    }

    [Fact]
    public async Task Frozen_Evaluation_SuiteHasMoreMembersThanPlanned_CompletesAsInconclusiveSuiteNotCovered()
    {
        // The run is complete (everything it planned reported), but it planned two of the suite's three required
        // cases: a policy that demands the suite may not call that PASS, so the verdict is INCONCLUSIVE.
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        // The manifest declares what an upload would: the two executions it lists.
        await using var world = await StartWithQueueAsync(database: owned.Name, suiteMemberCount: 3, plannedCount: 2);
        var runId = world.RunId;
        var executions = world.Plan.Executions;
        await SeedPinnedPolicyBodyAsync(world, runId, $"{{\"required_suites\":[\"probe-suite-{runId:N}\"]}}");
        (await world.CountAsync("planned_execution", $"org_id = '{world.Org:D}' and run_id = '{runId:D}'")).ShouldBe(2);
        (await world.ScalarAsync<long>(
            "select count(*) from public.suite_member sm join public.run r on r.suite_revision_id = sm.suite_revision_id "
            + $"where r.org_id = '{world.Org:D}' and r.id = '{runId:D}'"))
            .ShouldBe(3, "the suite revision holds one member the run never planned");

        await SetRunStateAsync(world, runId, "collecting");
        await StoreEventsAsync(
            world,
            runId,
            new StoredEvent(Producer, 1, "test.finished", "passed", ExecutionKey: executions[0].ExecutionKey),
            new StoredEvent(Producer, 2, "test.finished", "passed", ExecutionKey: executions[1].ExecutionKey));
        await CloseSlotAsync(world, runId, Producer, declaredLastSequence: 2, declaredCount: 2);

        var (outcome, finalization) = await ReconcileAndFinishAsync(world, runId);

        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared, Describe(outcome));
        outcome.Comparison.ShouldNotBeNull().Missing.ShouldBeEmpty(Describe(outcome));
        finalization.ShouldNotBeNull().Completeness.ShouldBe(ReconcileFinisher.Complete, Describe(outcome));
        (await StateAsync(world, runId)).ShouldBe("complete");

        await DispatchFrozenEvaluationsAsync(world, expectedDone: 1);

        (await EvaluationRowsAsync(world)).ShouldBe(1);
        (await world.ScalarAsync<string>(
            $"select completeness || '|' || decision from public.evaluation where org_id = '{world.Org:D}' and run_id = '{runId:D}'"))
            .ShouldBe("complete|INCONCLUSIVE");
        (await world.ScalarAsync<string>(
            $"select array_to_string(reasons, ',') from public.evaluation where org_id = '{world.Org:D}' and run_id = '{runId:D}'"))
            .ShouldContain("suite_not_covered");
    }

    [Fact]
    public async Task Frozen_Evaluation_LateSecondRevision_QueuesAndStoresSecondEvaluation()
    {
        // Dispatching and polling claim every due row of the database, so this case owns one.
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await EvaluateFirstAndLateRevisionAsync(world);

        (await FrozenEvaluationTaskCountAsync(world)).ShouldBe(2);
        (await EvaluationRowsAsync(world)).ShouldBe(2);
        (await world.ScalarAsync<long>(
            "select count(distinct evidence_revision) from public.evaluation where mode = 'live' "
            + $"and org_id = '{world.Org:D}' and run_id = '{world.RunId:D}'"))
            .ShouldBe(2, "each frozen revision gets its own immutable live evaluation");
    }

    [Fact]
    public async Task Frozen_Evaluation_ReplayRecordedRevision_QueuesNoFurtherEvaluation()
    {
        // Dispatching and polling claim every due row of the database, so this case owns one.
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await EvaluateFirstAndLateRevisionAsync(world);

        var (_, replay) = await ReconcileAndFinishOnHostAsync(world, world.RunId, lateTrigger: true);
        replay.ShouldNotBeNull().RevisionNo.ShouldBe(2);
        await DispatchFrozenEvaluationsAsync(world, expectedDone: 2);

        (await RevisionCountAsync(world)).ShouldBe(2);
        (await FrozenEventRowsOfRunAsync(world, world.RunId)).ShouldBe(2);
        (await FrozenEvaluationTaskCountAsync(world)).ShouldBe(2);
        (await EvaluationRowsAsync(world)).ShouldBe(2);
    }

    [Fact]
    public async Task Frozen_Evaluation_FaultAfterInsert_QueueRetriesToSameDecidingColumns()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EVIDGATE:Tasks:BackoffBaseSeconds"] = "1",
            ["EVIDGATE:Tasks:BackoffMaxSeconds"] = "1",
        }).Build();
        // Dispatch and poll claim every due row of the database, so this case owns one.
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await IngestTestWorld.StartAsync(_fixture, IngestTestWorld.Writer(),
            database: owned.Name,
            services: services =>
            {
                services.AddEvidgateTasks(configuration);
                services.RemoveAll<ITaskHandlerInvoker>();
                services.AddSingleton<FaultingEvaluationTaskHandler>();
                services.AddSingleton<ITaskHandlerInvoker>(provider =>
                    new TaskHandlerAdapter<EvidenceRevisionFrozenPayload>(
                        provider.GetRequiredService<FaultingEvaluationTaskHandler>()));
            });
        await RecordPlanAttemptsAsync(world, skip: 1);
        await SeedPinnedPolicyAsync(world, world.RunId, "trace");
        await StartIncompleteRunAsync(world);
        await world.Host.Services.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(Token);
        var consumer = world.Host.Services.GetRequiredService<TaskConsumer>();
        var probe = world.Host.Services.GetRequiredService<FaultingEvaluationTaskHandler>();
        var taskId = await world.ScalarAsync<Guid>(
            $"select id from public.task where org_id = '{world.Org:D}' "
            + $"and task_type = '{EvidenceRevisionFrozenContract.OutboxTaskType}'");

        (await consumer.PollOnceAsync(DefaultQueue, Token)).ShouldBe(1);
        (await world.ScalarAsync<string>($"select state from public.task where id = '{taskId:D}'")).ShouldBe("retry");
        (await EvaluationRowsAsync(world)).ShouldBe(0, "the failed consumer attempt must roll the INSERT back");
        probe.Snapshots.Count.ShouldBe(1, "the first attempt computed and inserted before the injected fault");

        await AwaitFrozenTaskRetryAsync(world, taskId);
        (await consumer.PollOnceAsync(DefaultQueue, Token)).ShouldBe(1);
        (await world.ScalarAsync<string>($"select state from public.task where id = '{taskId:D}'")).ShouldBe("done");
        (await world.ScalarAsync<int>($"select attempts from public.task where id = '{taskId:D}'")).ShouldBe(2);
        (await EvaluationRowsAsync(world)).ShouldBe(1);
        probe.Snapshots.Count.ShouldBe(2);
        probe.Snapshots[1].ShouldBe(probe.Snapshots[0], "the re-claimed task must reproduce every deciding column");
    }

    private async Task EvaluateFirstAndLateRevisionAsync(IngestTestWorld world)
    {
        await SeedPinnedPolicyAsync(world, world.RunId, "trace");
        await StartIncompleteRunAsync(world);
        await OpenLateWindowAsync(world, world.RunId);
        await DispatchFrozenEvaluationsAsync(world, expectedDone: 1);
        (await EvaluationRowsAsync(world)).ShouldBe(1, "the first revision was actually consumed");

        var late = await IngestQaRequests.PostEventsAsync(world.Client, world.RunId,
            IngestQaRequests.Batch(IngestQaRequests.Event(Guid.CreateVersion7(),
                world.Plan.Executions[^1].ExecutionKey, sequence: 2)));
        late.Status.ShouldBe(HttpStatusCode.OK, late.ErrorMessage);
        await DispatchAndReconcileAsync(world, expectedReconciles: 1);
        await DispatchFrozenEvaluationsAsync(world, expectedDone: 2);
    }

    private static async Task DispatchFrozenEvaluationsAsync(IngestTestWorld world, int expectedDone)
    {
        await world.Host.Services.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(Token);
        var consumer = world.Host.Services.GetRequiredService<TaskConsumer>();
        for (var poll = 0; poll < 12; poll++)
        {
            var done = await world.ScalarAsync<long>(
                $"select count(*) from public.task where org_id = '{world.Org:D}' "
                + $"and task_type = '{EvidenceRevisionFrozenContract.OutboxTaskType}' and state = 'done'");
            if (done == expectedDone)
            {
                return;
            }

            await consumer.PollOnceAsync(DefaultQueue, Token);
        }

        throw new ShouldAssertException($"expected {expectedDone} completed frozen-revision evaluation tasks");
    }

    /// <summary>The evaluation rows of the world's run: each revision decides once, and another tenant never counts.</summary>
    private static Task<long> EvaluationRowsAsync(IngestTestWorld world) =>
        world.CountAsync("evaluation", $"org_id = '{world.Org:D}' and run_id = '{world.RunId:D}'");

    private static Task<long> FrozenEvaluationTaskCountAsync(IngestTestWorld world) =>
        world.ScalarAsync<long>(
            $"select count(*) from public.task where org_id = '{world.Org:D}' "
            + $"and task_type = '{EvidenceRevisionFrozenContract.OutboxTaskType}'");

    private static async Task AwaitFrozenTaskRetryAsync(IngestTestWorld world, Guid taskId)
    {
        var started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(30))
        {
            if (await world.ScalarAsync<bool>(
                $"select state = 'retry' and available_at <= now() from public.task where id = '{taskId:D}'"))
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), Token);
        }

        throw new ShouldAssertException("the failed evaluation task never became runnable again");
    }

    private sealed class FaultingEvaluationTaskHandler(
        EvidenceRevisionFrozenTaskHandler inner,
        IServiceScopeFactory services) : ITaskHandler<EvidenceRevisionFrozenPayload>
    {
        public string TaskType => EvidenceRevisionFrozenContract.OutboxTaskType;

        public List<string> Snapshots { get; } = [];

        public async ValueTask HandleAsync(
            EvidenceRevisionFrozenPayload payload, ITenantScope? scope, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(scope);
            await inner.HandleAsync(payload, scope, cancellationToken);
            await using var child = services.CreateAsyncScope();
            var snapshot = await child.ServiceProvider.GetRequiredService<ITenantDb>()
                .QuerySingleOrDefaultAsync<string>(
                    """
                    select jsonb_build_object('decision', decision, 'reasons', reasons, 'missing', missing,
                        'completeness', completeness, 'outcome', outcome, 'policy_hash', policy_hash,
                        'manifest_hash', manifest_hash, 'exceptions_hash', exceptions_hash)::text
                      from public.evaluation
                     where org_id = @org_id and run_id = @run_id and evidence_revision = @revision
                    """,
                    new { org_id = scope.OrgId, run_id = payload.RunId, revision = payload.EvidenceRevisionNo },
                    cancellationToken);
            Snapshots.Add(snapshot.ShouldNotBeNull());
            if (Snapshots.Count == 1)
            {
                throw new InvalidOperationException("injected failure after evaluation INSERT and before commit");
            }
        }
    }
}
