using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Application.Evaluation;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class FinalizeEndpointTests
{
    private const string CiShardId = "shard-1";
    private const int CiShardIndex = 1;

    /// <summary>
    /// The finalize body accepts <c>stopped_by = setup_error</c> beside <c>shard_timeout</c> for both caller kinds,
    /// keeps the first close's reason on repeats, and a shard closed with <c>setup_error</c> reconciles as
    /// <c>setup_error</c> (never <c>shard_timeout</c>), stays incomplete and never evaluates to PASS.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Finalize_SetupError_ReconcilesIncompleteAndDecidesInconclusive(bool agentCaller, bool withPassingEvents)
    {
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts);
        using var run = await ArrangeRunAsync(world, agentCaller);
        var lastSequence = withPassingEvents ? 1L : 0L;
        var count = withPassingEvents ? 1 : 0;
        if (withPassingEvents)
        {
            await PostPassingEventAsync(world, run);
        }

        await AssertStopRefusalsLeaveSlotOpenAsync(world, run, lastSequence, count);

        var first = await FinalizeAsAsync(world, run, lastSequence, count, "setup_error");
        first.Status.ShouldBe(HttpStatusCode.Accepted, first.ErrorMessage);
        (await JobSlotClosedAsync(world, run.RunId, run.ProducerId)).ShouldBeTrue();
        (await JobSlotStoppedByAsync(world, run.RunId, run.ProducerId)).ShouldBe("setup_error");

        await AssertRepeatsKeepFirstStopAsync(world, run, lastSequence, count);
        await AssertReconcilesIncompleteWithSetupErrorAsync(world, run, withPassingEvents);
        await EvaluateFrozenRevisionAsync(world, run.RunId);
        await AssertInconclusiveDecisionAsync(world, run.RunId);
    }

    /// <summary>
    /// Positive control: the same run without <c>stopped_by</c> completes and evaluates to PASS, so the
    /// <c>setup_error</c> stop is what drove the incomplete verdict above.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Finalize_WithoutStoppedBy_Complete_ReconcilesCompleteAndDecidesPass(bool agentCaller)
    {
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts);
        using var run = await ArrangeRunAsync(world, agentCaller);
        await PostPassingEventAsync(world, run);

        var finalized = await FinalizeAsAsync(world, run, lastSequence: 1, count: 1, stoppedBy: null);

        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        await world.CollectAsync(run.RunId);
        var outcome = await world.ReconcileAsync(run.RunId);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared);
        var comparison = outcome.Comparison.ShouldNotBeNull();
        comparison.Missing.ShouldBeEmpty();
        comparison.EventsMatch.ShouldBeTrue();
        (await world.RevisionSummaryAsync(run.RunId)).ShouldBe("complete|{}");
        (await JobScalarAsync<string>(world, $"select state from public.run where id = '{run.RunId:D}'"))
            .ShouldBe("complete");

        await EvaluateFrozenRevisionAsync(world, run.RunId);
        var answer = await DecisionAsync(world, run.RunId);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Text("decision").ShouldBe("PASS");
    }

    /// <summary>A <c>setup_error</c> close is not a timeout: it must leave the shard-timeout counter unchanged.</summary>
    [Fact]
    public async Task Finalize_SetupError_CloseDoesNotCountShardTimeout()
    {
        using var listener = new MeterListener();
        var measured = 0;
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == EvidgateTelemetry.MeterName
                && instrument.Name == EvidgateTelemetry.ShardTimeoutMetricName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => Interlocked.Increment(ref measured));
        listener.Start();

        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts);
        using var run = await ArrangeRunAsync(world, agentCaller: false);
        var beforeSetupError = Volatile.Read(ref measured);

        var accepted = await FinalizeAsAsync(world, run, lastSequence: 0, count: 0, stoppedBy: "setup_error");

        accepted.Status.ShouldBe(HttpStatusCode.Accepted, accepted.ErrorMessage);
        (await JobSlotStoppedByAsync(world, run.RunId, run.ProducerId)).ShouldBe("setup_error");
        var afterSetupError = Volatile.Read(ref measured);
        afterSetupError.ShouldBe(beforeSetupError, "a setup_error close must not count as a shard timeout");

        // Control in the same listener: a shard_timeout close is exactly what the counter counts.
        using var control = await ArrangeRunAsync(world, agentCaller: false, pinPolicy: false, ciTokenName: "ci-control");
        var timeout = await FinalizeAsAsync(world, control, lastSequence: 0, count: 0, stoppedBy: "shard_timeout");

        timeout.Status.ShouldBe(HttpStatusCode.Accepted, timeout.ErrorMessage);
        (await JobSlotStoppedByAsync(world, control.RunId, control.ProducerId)).ShouldBe("shard_timeout");
        Volatile.Read(ref measured).ShouldBe(afterSetupError + 1);
    }

    private static async Task AssertStopRefusalsLeaveSlotOpenAsync(
        JobLeaseWorld world, ArrangedRun run, long lastSequence, int count)
    {
        var unknown = await FinalizeAsAsync(world, run, lastSequence, count, "manual");

        unknown.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, unknown.ErrorMessage);
        unknown.ErrorCode.ShouldBe("request_invalid");
        Details(unknown).ShouldHaveSingleItem().GetProperty("path").GetString().ShouldBe("/stopped_by");

        // A present null is refused as well: the field is optional, not nullable.
        var presentNull = BodyOf(run, lastSequence, count);
        presentNull["stopped_by"] = null;
        var nullAnswer = await SendFinalizeAsync(world, run, presentNull);
        nullAnswer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, nullAnswer.ErrorMessage);
        nullAnswer.ErrorCode.ShouldBe("request_invalid");
        Details(nullAnswer).ShouldHaveSingleItem().GetProperty("path").GetString().ShouldBe("/stopped_by");

        (await JobSlotClosedAsync(world, run.RunId, run.ProducerId)).ShouldBeFalse();
        (await JobSlotStoppedByAsync(world, run.RunId, run.ProducerId)).ShouldBeNull();
    }

    private static async Task AssertRepeatsKeepFirstStopAsync(
        JobLeaseWorld world, ArrangedRun run, long lastSequence, int count)
    {
        var slotVersion = await JobScalarAsync<int>(
            world,
            $"select version from public.producer_slot where run_id = '{run.RunId:D}' and producer_id = '{run.ProducerId}'");
        var runVersion = await JobScalarAsync<int>(world, $"select version from public.run where id = '{run.RunId:D}'");

        var otherReason = await FinalizeAsAsync(world, run, lastSequence, count, "shard_timeout");
        otherReason.Status.ShouldBe(HttpStatusCode.Accepted, otherReason.ErrorMessage);
        var noReason = await FinalizeAsAsync(world, run, lastSequence, count, stoppedBy: null);
        noReason.Status.ShouldBe(HttpStatusCode.Accepted, noReason.ErrorMessage);

        (await JobSlotStoppedByAsync(world, run.RunId, run.ProducerId)).ShouldBe("setup_error");
        (await JobScalarAsync<int>(
            world,
            $"select version from public.producer_slot where run_id = '{run.RunId:D}' and producer_id = '{run.ProducerId}'"))
            .ShouldBe(slotVersion);
        (await JobScalarAsync<int>(world, $"select version from public.run where id = '{run.RunId:D}'"))
            .ShouldBe(runVersion);
        (await JobScalarAsync<long>(
            world,
            $"select count(*) from public.outbox where org_id = '{world.Org:D}' "
            + $"and task_type = '{RunReconcileContract.OutboxTaskType}' and aggregate_id = '{run.RunId:D}'"))
            .ShouldBe(1);
    }

    private static async Task AssertReconcilesIncompleteWithSetupErrorAsync(
        JobLeaseWorld world, ArrangedRun run, bool withPassingEvents)
    {
        await world.CollectAsync(run.RunId);
        var outcome = await world.ReconcileAsync(run.RunId);

        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared);
        var comparison = outcome.Comparison.ShouldNotBeNull();
        comparison.Missing.ShouldContain(reason =>
            reason.Code == ReconcileMissingCodes.SetupError
            && reason.ProducerId == run.ProducerId
            && reason.Detail == $"shard_index={run.ShardIndex}");
        comparison.Missing.ShouldNotContain(reason => reason.Code == ReconcileMissingCodes.ShardTimeout);

        var summary = await world.RevisionSummaryAsync(run.RunId);
        summary.ShouldNotBeNull();
        summary.ShouldStartWith("incomplete|");
        summary.ShouldContain("setup_error");
        summary.ShouldNotContain("shard_timeout");
        if (!withPassingEvents)
        {
            summary.ShouldContain("missing_result");
        }

        var stored = await JobScalarAsync<long>(
            world,
            $"select count(*) from unnest((select missing from public.evidence_revision where org_id = '{world.Org:D}' "
            + $"and run_id = '{run.RunId:D}' order by revision_no desc limit 1)) code where code = 'setup_error'");
        stored.ShouldBe(1, "the finisher stores each missing code once");
        (await JobScalarAsync<string>(world, $"select state from public.run where id = '{run.RunId:D}'"))
            .ShouldBe("incomplete");
    }

    private static async Task AssertInconclusiveDecisionAsync(JobLeaseWorld world, Guid runId)
    {
        var answer = await DecisionAsync(world, runId);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Text("decision").ShouldBe("INCONCLUSIVE");
        answer.Text("run_state").ShouldBe("incomplete");
        answer.Body.GetProperty("missing").EnumerateArray().Select(code => code.GetString())
            .ShouldContain("setup_error");
        answer.Body.GetProperty("reasons").EnumerateArray().Select(code => code.GetString())
            .ShouldContain("setup_error");
    }

    /// <summary>Seeds a run with one planned execution and one slot, claiming a lease for the agent caller.</summary>
    private async Task<ArrangedRun> ArrangeRunAsync(
        JobLeaseWorld world, bool agentCaller, bool pinPolicy = true, string ciTokenName = "ci-ingest")
    {
        if (agentCaller)
        {
            var pool = await world.SeedPoolAsync();
            var agent = await world.SeedAgentAsync(pool);
            var runId = await world.SeedRunAsync();
            var job = await world.SeedAgentJobAsync(pool, runId);
            var plan = await world.SeedPlanAsync(runId, job.ProducerId, inShard: 1);
            await world.SeedSlotAsync(runId, job.ProducerId);
            var lease = await world.ClaimLeaseAsync(agent);
            if (pinPolicy)
            {
                await PinEmptyPolicyAsync(world, runId);
            }

            return new ArrangedRun(
                runId, job.ProducerId, job.ShardIndex, await world.ManifestHashAsync(runId), plan, agent, lease, null);
        }

        var ciRun = await world.SeedRunAsync();
        var ciPlan = await world.SeedPlanAsync(ciRun, CiShardId, inShard: 1);
        await world.SeedSlotAsync(ciRun, CiShardId, CiShardIndex);
        if (pinPolicy)
        {
            await PinEmptyPolicyAsync(world, ciRun);
        }

        var (ci, _) = await world.CiClientAsync(ciTokenName);
        return new ArrangedRun(
            ciRun, CiShardId, CiShardIndex, await world.ManifestHashAsync(ciRun), ciPlan, null, null, ci);
    }

    private async Task PinEmptyPolicyAsync(JobLeaseWorld world, Guid runId)
    {
        var revisionId = Guid.CreateVersion7();
        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        (await scope.ExecuteAsync(
            """
            insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, state, created_by)
            values (@id, @org_id, @project_id, 1, @hash, @body::jsonb, 'active', @created_by)
            """,
            ("id", revisionId),
            ("org_id", world.Org),
            ("project_id", world.Project),
            ("hash", "sha256:" + Convert.ToHexStringLower(
                SHA256.HashData(Encoding.UTF8.GetBytes($"policy|{runId:D}")))),
            ("body", "{}"),
            ("created_by", Guid.CreateVersion7()))).ShouldBe(1);
        await scope.CommitAsync();

        await _fixture.ExecuteAsync(
            world.Database,
            $"update public.run set policy_revision_id = '{revisionId:D}' where id = '{runId:D}'");
    }

    private static async Task PostPassingEventAsync(JobLeaseWorld world, ArrangedRun run)
    {
        ApiAnswer answer;
        if (run.Agent is { } agent)
        {
            answer = await world.PostAgentEventsAsync(
                agent,
                run.RunId,
                JobLeaseWorld.AgentEvent(
                    Guid.CreateVersion7(), run.Plan[0].ExecutionKey, 1, run.Lease!.JobId, run.Lease.Epoch, run.ProducerId));
        }
        else
        {
            answer = await IngestQaRequests.PostEventsAsync(
                run.Ci!,
                run.RunId,
                IngestQaRequests.Batch(
                    IngestQaRequests.Event(Guid.CreateVersion7(), run.Plan[0].ExecutionKey, 1, producerId: run.ProducerId)));
        }

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
    }

    private static async Task EvaluateFrozenRevisionAsync(JobLeaseWorld world, Guid runId)
    {
        var revisionId = Guid.Parse(await JobScalarAsync<string>(
            world,
            $"select id::text from public.evidence_revision where org_id = '{world.Org:D}' "
            + $"and run_id = '{runId:D}' order by revision_no desc limit 1"));
        var revisionNo = await JobScalarAsync<int>(
            world,
            $"select revision_no from public.evidence_revision where org_id = '{world.Org:D}' "
            + $"and run_id = '{runId:D}' order by revision_no desc limit 1");
        await using var scope = await world.Host.Services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, cancellationToken: TestContext.Current.CancellationToken);
        await using var services = world.Host.Services.CreateAsyncScope();
        var handler = services.ServiceProvider.GetRequiredService<EvidenceRevisionFrozenTaskHandler>();

        await handler.HandleAsync(
            new EvidenceRevisionFrozenPayload(world.Org, world.Project, runId, revisionId, revisionNo),
            scope,
            TestContext.Current.CancellationToken);
        await scope.CommitAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<ApiAnswer> DecisionAsync(JobLeaseWorld world, Guid runId)
    {
        var token = world.Host.Services.GetRequiredService<CiProducerTokens>()
            .Mint(new CiProducerRequest(world.Org, world.Project, Guid.CreateVersion7(), ["decision:read"])).Token;

        return await world.Client.SendAsync(
            HttpMethod.Get,
            $"/v1/runs/{runId:D}/decision",
            headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", token));
    }

    private static Task<ApiAnswer> FinalizeAsAsync(
        JobLeaseWorld world, ArrangedRun run, long lastSequence, int count, string? stoppedBy)
    {
        var body = BodyOf(run, lastSequence, count);
        if (stoppedBy is not null)
        {
            body["stopped_by"] = stoppedBy;
        }

        return SendFinalizeAsync(world, run, body);
    }

    private static Dictionary<string, object?> BodyOf(ArrangedRun run, long lastSequence, int count) =>
        new(StringComparer.Ordinal)
        {
            ["producer_id"] = run.ProducerId,
            ["shard"] = run.ShardIndex,
            ["last_sequence"] = lastSequence,
            ["count"] = count,
            ["manifest_hash"] = run.ManifestHash,
        };

    private static Task<ApiAnswer> SendFinalizeAsync(
        JobLeaseWorld world, ArrangedRun run, Dictionary<string, object?> body)
    {
        var client = run.Ci ?? world.Client;
        Action<HttpRequestHeaders> headers = run.Agent is { } agent
            ? JobLeaseWorld.As(agent)
            : static _ => { };

        return client.SendAsync(HttpMethod.Post, $"/v1/runs/{run.RunId:D}/finalize", headers, body, NewKey());
    }

    private static Task<bool> JobSlotClosedAsync(JobLeaseWorld world, Guid runId, string producerId) =>
        world.ScalarAsync<bool>(
            $"select closed_at is not null from public.producer_slot where run_id = '{runId:D}' and producer_id = '{producerId}'");

    private static Task<string?> JobSlotStoppedByAsync(JobLeaseWorld world, Guid runId, string producerId) =>
        world.ScalarAsync<string?>(
            $"select stopped_by from public.producer_slot where run_id = '{runId:D}' and producer_id = '{producerId}'");

    private static Task<T> JobScalarAsync<T>(JobLeaseWorld world, string sql) => world.ScalarAsync<T>(sql);

    private sealed record ArrangedRun(
        Guid RunId,
        string ProducerId,
        int ShardIndex,
        string ManifestHash,
        IReadOnlyList<PlannedExecutionRow> Plan,
        LeaseAgent? Agent,
        ClaimedLease? Lease,
        HttpClient? Ci) : IDisposable
    {
        public void Dispose() => Ci?.Dispose();
    }
}
