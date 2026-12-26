using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ReconcileRunTests
{
    [Fact]
    public async Task Reconcile_TwoShards_OneStoppedByTimeout_NamesOnlyThatShard_AndEvaluationIsInconclusive()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(database: owned.Name, slots: 2);
        var runId = world.RunId;
        await SeedPinnedPolicyBodyAsync(world, runId, "{}");
        await SetRunStateAsync(world, runId, "collecting");
        await CloseSlotAsync(world, runId, Producer, declaredLastSequence: 1, declaredCount: 1, stoppedBy: "shard_timeout");
        await CloseSlotAsync(world, runId, SecondProducer, declaredLastSequence: 0, declaredCount: 0);
        await StoreEventsAsync(
            world,
            runId,
            new StoredEvent(Producer, 1, "test.finished", "passed", ExecutionKey: world.Plan.Executions[0].ExecutionKey));

        var (outcome, finalization) = await ReconcileAndFinishAsync(world, runId);

        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared, Describe(outcome));
        var comparison = outcome.Comparison.ShouldNotBeNull();
        comparison.Missing.ShouldContain(missing =>
            missing.Code == ReconcileMissingCodes.ShardTimeout && missing.ProducerId == Producer
            && missing.Detail == "shard_index=1");
        comparison.Missing.ShouldNotContain(missing =>
            missing.Code == ReconcileMissingCodes.ShardTimeout && missing.ProducerId == SecondProducer);
        finalization.ShouldNotBeNull().Completeness.ShouldBe(ReconcileFinisher.Incomplete);
        (await StateAsync(world, runId)).ShouldBe("incomplete");

        var revision = await RevisionSummaryAsync(world, runId);
        revision.Missing.ShouldContain(ReconcileMissingCodes.ShardTimeout);

        await DispatchFrozenEvaluationsAsync(world, expectedDone: 1);

        (await world.ScalarAsync<string>(
            $"select decision from public.evaluation where org_id = '{world.Org:D}' and run_id = '{runId:D}'"))
            .ShouldBe("INCONCLUSIVE");
        (await world.ScalarAsync<string>(
            $"select array_to_string(missing, ',') from public.evaluation where org_id = '{world.Org:D}' and run_id = '{runId:D}'"))
            .ShouldContain("shard_timeout");
        (await world.ScalarAsync<string>(
            $"select array_to_string(reasons, ',') from public.evaluation where org_id = '{world.Org:D}' and run_id = '{runId:D}'"))
            .ShouldContain("shard_timeout");
    }

    [Fact]
    public async Task HttpFinalize_TwoShards_StoppedByTimeout_QueuedReconcileAndEvaluate_DecidesInconclusive()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        var capture = new ReconciliationCapture();
        await using var world = await StartWithQueueAsync(
            database: owned.Name,
            slots: 2,
            boundOwnerId: IngestTestWorld.OwnerId,
            // Both planned executions must be free: the events posted below record their attempts.
            attemptsSkip: 2,
            configure: services =>
            {
                services.AddSingleton(capture);
                services.RemoveAll<IRunReconciler>();
                services.AddScoped<IRunReconciler>(provider => new CapturingReconciler(
                    new RunReconciler(
                        provider.GetRequiredService<ITenantDb>(),
                        provider.GetRequiredService<ITenantScopeAccessor>(),
                        provider.GetRequiredService<IEvidenceFreeze>()),
                    provider.GetRequiredService<ReconciliationCapture>()));
            });
        var runId = world.RunId;
        await SeedPinnedPolicyBodyAsync(world, runId, "{}");
        await world.SetRunStateAsync("running");
        var hash = await world.ScalarAsync<string>(
            $"select manifest_hash from public.manifest where id = "
            + $"(select manifest_id from public.run where id = '{runId:D}')");

        var firstEvents = await IngestQaRequests.PostEventsAsync(
            world.Client,
            runId,
            IngestQaRequests.Batch(IngestQaRequests.Event(
                Guid.CreateVersion7(),
                world.Plan.Executions[0].ExecutionKey,
                sequence: 1,
                producerId: Producer)));
        firstEvents.Status.ShouldBe(HttpStatusCode.OK, firstEvents.ErrorMessage);
        firstEvents.Body.GetProperty("accepted").GetInt32().ShouldBe(1);
        var secondEvents = await IngestQaRequests.PostEventsAsync(
            world.Client,
            runId,
            IngestQaRequests.Batch(IngestQaRequests.Event(
                Guid.CreateVersion7(),
                world.Plan.Executions[1].ExecutionKey,
                sequence: 1,
                producerId: SecondProducer)));
        secondEvents.Status.ShouldBe(HttpStatusCode.OK, secondEvents.ErrorMessage);
        secondEvents.Body.GetProperty("accepted").GetInt32().ShouldBe(1);

        var first = await FinalizeOverHttpAsync(world, runId, Producer, shard: 1, hash!, stoppedBy: "shard_timeout");
        first.Status.ShouldBe(HttpStatusCode.Accepted, first.ErrorMessage);
        var second = await FinalizeOverHttpAsync(world, runId, SecondProducer, shard: 2, hash!);
        second.Status.ShouldBe(HttpStatusCode.Accepted, second.ErrorMessage);

        await DispatchAndReconcileAsync(world, expectedReconciles: 2);
        await DispatchFrozenEvaluationsAsync(world, expectedDone: 1);

        capture.Outcomes.Select(outcome => outcome.Disposition).ShouldContain(ReconcileDisposition.Compared);
        var compared = capture.Outcomes
            .Where(outcome => outcome.Comparison is not null)
            .Select(outcome => outcome.Comparison!)
            .FirstOrDefault(comparison => comparison.Missing.Any(missing =>
                missing.Code == ReconcileMissingCodes.ShardTimeout));
        compared.ShouldNotBeNull("the queued reconciler must have compared the two closed shards");
        var timeouts = compared.Missing
            .Where(missing => missing.Code == ReconcileMissingCodes.ShardTimeout)
            .ToArray();
        var timeout = timeouts.ShouldHaveSingleItem();
        timeout.ProducerId.ShouldBe(Producer);
        timeout.Detail.ShouldBe("shard_index=1");
        compared.Missing.ShouldNotContain(missing => missing.ProducerId == SecondProducer);

        (await world.ScalarAsync<bool>(
            $"select collection_deadline_at > now() from public.run where id = '{runId:D}'")).ShouldBeTrue();
        (await world.ScalarAsync<string>($"select state from public.run where id = '{runId:D}'"))
            .ShouldBe("incomplete");
        (await world.ScalarAsync<string>(
            $"select array_to_string(missing, ',') from public.evidence_revision where org_id = '{world.Org:D}' and run_id = '{runId:D}'"))
            .ShouldContain("shard_timeout");

        await using var ciHost = TenancyApiFactory.Ci(_fixture.AppConnectionString(world.Database));
        using var ciClient = ciHost.CreateClient();
        var token = ciHost.Services.GetRequiredService<CiProducerTokens>()
            .Mint(new CiProducerRequest(world.Org, world.Project, Guid.CreateVersion7(), ["decision:read"])).Token;
        var answer = await ciClient.SendAsync(
            HttpMethod.Get,
            $"/v1/runs/{runId:D}/decision",
            headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", token));

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Text("decision").ShouldBe("INCONCLUSIVE");
        answer.Text("run_state").ShouldBe("incomplete");
        answer.Body.GetProperty("missing").EnumerateArray().Select(code => code.GetString())
            .ShouldContain("shard_timeout");
        answer.Body.GetProperty("reasons").EnumerateArray().Select(code => code.GetString())
            .ShouldContain("shard_timeout");
    }

    private static Task<ApiAnswer> FinalizeOverHttpAsync(
        IngestTestWorld world,
        Guid runId,
        string producerId,
        int shard,
        string manifestHash,
        string? stoppedBy = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["producer_id"] = producerId,
            ["shard"] = shard,
            ["last_sequence"] = 1L,
            ["count"] = 1,
            ["manifest_hash"] = manifestHash,
        };
        if (stoppedBy is not null)
        {
            body["stopped_by"] = stoppedBy;
        }

        return RegistryApi.SendRawAsync(
            world.Client,
            HttpMethod.Post,
            $"/v1/runs/{runId:D}/finalize",
            _ => { },
            JsonSerializer.Serialize(body),
            Guid.CreateVersion7().ToString("D"));
    }

    private sealed class ReconciliationCapture
    {
        private readonly List<ReconcileOutcome> _outcomes = [];

        public ReconcileOutcome[] Outcomes
        {
            get
            {
                lock (_outcomes)
                {
                    return [.. _outcomes];
                }
            }
        }

        public void Add(ReconcileOutcome outcome)
        {
            lock (_outcomes)
            {
                _outcomes.Add(outcome);
            }
        }
    }

    private sealed class CapturingReconciler(IRunReconciler inner, ReconciliationCapture capture) : IRunReconciler
    {
        public async ValueTask<ReconcileOutcome> ReconcileAsync(
            Guid runId,
            bool lateTrigger,
            bool reprocessTrigger,
            CancellationToken cancellationToken)
        {
            var outcome = await inner.ReconcileAsync(runId, lateTrigger, reprocessTrigger, cancellationToken)
                .ConfigureAwait(false);
            capture.Add(outcome);

            return outcome;
        }
    }
}
