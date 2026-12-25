// Agent-epoch half of the reconcile suite: a start an agent sent from a lease epoch the job has moved past is settled
// when the next holder finished the same test with a higher attempt number, and stays unfinished in every other case.
// Partial file of ReconcileRunTests so it drives the same worlds and helpers as the rest of the suite.
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ReconcileRunTests
{
    /// <summary>The claim answer's members the agent-epoch cases send and finalize from.</summary>
    private sealed record ClaimedWithOffset(
        Guid JobId, Guid LeaseId, int Epoch, int AttemptOffset, string ProducerId, int Shard, string ManifestHash);

    /// <summary>The world a takeover case arranges: one pool, two agents, one run, one job and its plan.</summary>
    private sealed record TakeoverSeed(
        JobLeaseWorld World,
        LeaseAgent HolderA,
        LeaseAgent HolderB,
        Guid Run,
        Guid Job,
        string Shard,
        IReadOnlyList<PlannedExecutionRow> Plan,
        ClaimedWithOffset First);

    private static ClaimedWithOffset Claimed(ApiAnswer answer)
    {
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var job = answer.Body.GetProperty("job");
        job.ValueKind.ShouldBe(JsonValueKind.Object, answer.Body.GetRawText());
        return new ClaimedWithOffset(
            job.GetProperty("job_id").GetGuid(),
            job.GetProperty("lease_id").GetGuid(),
            job.GetProperty("epoch").GetInt32(),
            job.GetProperty("attempt_offset").GetInt32(),
            job.GetProperty("producer_id").GetString()!,
            job.GetProperty("shard").GetInt32(),
            job.GetProperty("manifest_hash").GetString()!);
    }

    /// <summary>
    /// One run whose single job is claimed by holder A: a pool of one, two agents, two planned executions in the job's
    /// shard and the slot the job's seed created.
    /// </summary>
    private async Task<TakeoverSeed> SeedTakeoverAsync()
    {
        var world = await JobLeaseWorld.StartAsync(_fixture, _hosts);
        var pool = await world.SeedPoolAsync(cap: 1);
        var holderA = await world.SeedAgentAsync(pool);
        var holderB = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 2);
        await world.SeedSlotAsync(run, shard);
        var first = Claimed(await world.ClaimAsync(holderA));
        first.JobId.ShouldBe(job);
        first.Epoch.ShouldBe(1);
        return new TakeoverSeed(world, holderA, holderB, run, job, shard, plan, first);
    }

    /// <summary>Expires holder A's lease and lets holder B claim the job, answering the new lease.</summary>
    private static async Task<ClaimedWithOffset> TakeOverAsync(TakeoverSeed seed)
    {
        await seed.World.SetLeaseEndAsync(seed.First.LeaseId, TimeSpan.FromSeconds(-5));
        var second = Claimed(await seed.World.ClaimAsync(seed.HolderB));
        second.JobId.ShouldBe(seed.Job);
        second.Epoch.ShouldBe(2);
        return second;
    }

    /// <summary>One agent-authenticated finalize of the shard, built from the claim answer.</summary>
    private static Task<ApiAnswer> FinalizeAsAgentAsync(
        JobLeaseWorld world, LeaseAgent agent, Guid runId, ClaimedWithOffset claim, long lastSequence, int count) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{runId:D}/finalize",
            JobLeaseWorld.As(agent),
            new
            {
                producer_id = claim.ProducerId,
                shard = claim.Shard,
                last_sequence = lastSequence,
                count,
                manifest_hash = claim.ManifestHash,
            },
            Guid.NewGuid().ToString("N"));

    /// <summary>The run's latest revision summary after a reconcile, asserting the attempt was compared.</summary>
    private static async Task<string> ReconciledSummaryAsync(JobLeaseWorld world, Guid runId)
    {
        var outcome = await world.ReconcileAsync(runId);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared, Describe(outcome));
        return await world.RevisionSummaryAsync(runId);
    }

    /// <summary>
    /// Holder A starts a test and dies; holder B claims the job, runs the test with the next attempt number the
    /// claim's <c>attempt_offset</c> names and finishes it; the run is complete and decided on B's result, while A's
    /// failed attempt stays visible in the run's attempts.
    /// </summary>
    [Fact]
    public async Task AgentEpoch_DeadHolderStart_NextHolderHigherAttemptFinish_CompletesOnNextHoldersResult()
    {
        var seed = await SeedTakeoverAsync();
        await using var world = seed.World;
        await world.PinPlannedCasesPolicyAsync(seed.Run);
        var key0 = seed.Plan[0].ExecutionKey;
        var key1 = seed.Plan[1].ExecutionKey;

        (await world.PostAgentEventsAsync(
            seed.HolderA,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 1, seed.Job, seed.First.Epoch, seed.Shard, attemptNo: 1,
                type: "test.started", status: null),
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key1, 2, seed.Job, seed.First.Epoch, seed.Shard, attemptNo: 1,
                type: "test.started", status: null),
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key1, 3, seed.Job, seed.First.Epoch, seed.Shard, attemptNo: 1,
                status: "failed"))).Status.ShouldBe(HttpStatusCode.OK);

        var second = await TakeOverAsync(seed);
        second.AttemptOffset.ShouldBe(1, "A's attempt 1 is the highest stored for the shard");
        var nextAttempt = 1 + second.AttemptOffset;
        (await world.PostAgentEventsAsync(
            seed.HolderB,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 1, seed.Job, second.Epoch, seed.Shard, attemptNo: nextAttempt,
                type: "test.started", status: null),
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 2, seed.Job, second.Epoch, seed.Shard, attemptNo: nextAttempt,
                status: "passed"),
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key1, 3, seed.Job, second.Epoch, seed.Shard, attemptNo: nextAttempt,
                type: "test.started", status: null),
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key1, 4, seed.Job, second.Epoch, seed.Shard, attemptNo: nextAttempt,
                status: "passed"))).Status.ShouldBe(HttpStatusCode.OK);

        var finalized = await FinalizeAsAgentAsync(world, seed.HolderB, seed.Run, second, lastSequence: 4, count: 4);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        await world.CollectAsync(seed.Run);

        (await ReconciledSummaryAsync(world, seed.Run)).ShouldBe("complete|{}");
        (await world.RunStateAsync(seed.Run)).ShouldBe("complete");
        (await world.EvaluateLatestRevisionAsync(seed.Run)).ShouldBe(
            "INCONCLUSIVE", "A's failed attempt before B's pass counts against the flaky budget of zero");
        (await world.ScalarAsync<string>(
            $"select array_to_string(reasons, ',') from public.evaluation where run_id = '{seed.Run:D}'"))
            .ShouldBe("flaky_budget_exceeded");

        var attempts = await world.ScalarAsync<string>(
            "select coalesce(string_agg(execution_key || ':' || attempt_no || ':' || raw_status, ',' "
            + "order by execution_key, attempt_no), '') from public.case_attempt "
            + $"where org_id = '{world.Org:D}' and run_id = '{seed.Run:D}'");
        attempts.ShouldBe($"{key0}:2:passed,{key1}:1:failed,{key1}:2:passed",
            "A's failed attempt stays visible and B's attempt 2 decides both tests");
    }

    /// <summary>
    /// Negative: holder B claims the job and starts the dead holder's test but never finishes it, so the start stays
    /// unfinished and the run stays incomplete.
    /// </summary>
    [Fact]
    public async Task AgentEpoch_NextHolderDoesNotFinish_StaysIncomplete()
    {
        var seed = await SeedTakeoverAsync();
        await using var world = seed.World;
        var key0 = seed.Plan[0].ExecutionKey;
        (await world.PostAgentEventsAsync(
            seed.HolderA,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 1, seed.Job, seed.First.Epoch, seed.Shard, attemptNo: 1,
                type: "test.started", status: null))).Status.ShouldBe(HttpStatusCode.OK);

        var second = await TakeOverAsync(seed);
        (await world.PostAgentEventsAsync(
            seed.HolderB,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 1, seed.Job, second.Epoch, seed.Shard, attemptNo: 2,
                type: "test.started", status: null))).Status.ShouldBe(HttpStatusCode.OK);
        var finalized = await FinalizeAsAgentAsync(world, seed.HolderB, seed.Run, second, lastSequence: 1, count: 1);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        await world.CollectAsync(seed.Run);

        var outcome = await world.ReconcileAsync(seed.Run);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared, Describe(outcome));
        var comparison = outcome.Comparison.ShouldNotBeNull();
        comparison.Missing.ShouldContain(missing =>
            missing.Code == ReconcileMissingCodes.UnknownStatus && missing.Detail == "null_status=0;unfinished=2");
        (await world.RevisionSummaryAsync(seed.Run)).ShouldStartWith("incomplete|");
    }

    /// <summary>
    /// Negative: holder B finishes only another test, so the dead holder's start of the first test stays unfinished.
    /// </summary>
    [Fact]
    public async Task AgentEpoch_NextHolderFinishesOnlyAnotherTest_StaysIncomplete()
    {
        var seed = await SeedTakeoverAsync();
        await using var world = seed.World;
        var key0 = seed.Plan[0].ExecutionKey;
        var key1 = seed.Plan[1].ExecutionKey;
        (await world.PostAgentEventsAsync(
            seed.HolderA,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 1, seed.Job, seed.First.Epoch, seed.Shard, attemptNo: 1,
                type: "test.started", status: null))).Status.ShouldBe(HttpStatusCode.OK);

        var second = await TakeOverAsync(seed);
        (await world.PostAgentEventsAsync(
            seed.HolderB,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key1, 1, seed.Job, second.Epoch, seed.Shard, attemptNo: 2,
                type: "test.started", status: null),
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key1, 2, seed.Job, second.Epoch, seed.Shard, attemptNo: 2,
                status: "passed"))).Status.ShouldBe(HttpStatusCode.OK);
        var finalized = await FinalizeAsAgentAsync(world, seed.HolderB, seed.Run, second, lastSequence: 2, count: 2);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        await world.CollectAsync(seed.Run);

        var outcome = await world.ReconcileAsync(seed.Run);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared, Describe(outcome));
        var comparison = outcome.Comparison.ShouldNotBeNull();
        comparison.Missing.ShouldContain(missing =>
            missing.Code == ReconcileMissingCodes.UnknownStatus && missing.Detail == "null_status=0;unfinished=1");
        (await world.RevisionSummaryAsync(seed.Run)).ShouldStartWith("incomplete|");
    }

    /// <summary>
    /// Negative: holder A's own finish of the test arrives after the takeover, so it is stored stale and cannot settle
    /// the live start.
    /// </summary>
    [Fact]
    public async Task AgentEpoch_DeadHolderLateFinish_StaysIncomplete()
    {
        var seed = await SeedTakeoverAsync();
        await using var world = seed.World;
        var key0 = seed.Plan[0].ExecutionKey;
        (await world.PostAgentEventsAsync(
            seed.HolderA,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 1, seed.Job, seed.First.Epoch, seed.Shard, attemptNo: 1,
                type: "test.started", status: null))).Status.ShouldBe(HttpStatusCode.OK);

        var second = await TakeOverAsync(seed);
        (await world.PostAgentEventsAsync(
            seed.HolderA,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 2, seed.Job, seed.First.Epoch, seed.Shard, attemptNo: 2,
                status: "passed"))).Status.ShouldBe(HttpStatusCode.OK, "a late finish is stored as stale evidence");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where run_id = '{seed.Run:D}' and stale")).ShouldBe(1);
        var finalized = await FinalizeAsAgentAsync(world, seed.HolderB, seed.Run, second, lastSequence: 0, count: 0);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        await world.CollectAsync(seed.Run);

        var outcome = await world.ReconcileAsync(seed.Run);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared, Describe(outcome));
        var comparison = outcome.Comparison.ShouldNotBeNull();
        comparison.Missing.ShouldContain(missing =>
            missing.Code == ReconcileMissingCodes.UnknownStatus && missing.Detail == "null_status=0;unfinished=1");
        (await world.RevisionSummaryAsync(seed.Run)).ShouldStartWith("incomplete|");
    }

    /// <summary>
    /// Negative: a CI producer (no <c>job_id</c>) starts a test at attempt 1 and finishes it at attempt 2; the higher
    /// attempt does not settle the start, exactly as before the agent-epoch rule.
    /// </summary>
    [Fact]
    public async Task AgentEpoch_CiProducerHigherAttemptFinish_StaysIncomplete()
    {
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts);
        var run = await world.SeedRunAsync();
        var shard = "shard-1";
        var plan = await world.SeedPlanAsync(run, shard, inShard: 1);
        await world.SeedSlotAsync(run, shard);
        var (ci, _) = await world.CiClientAsync();
        using var ciClient = ci;
        var key = plan[0].ExecutionKey;
        var accepted = await IngestQaRequests.PostEventsAsync(
            ciClient,
            run,
            IngestQaRequests.Batch(
                IngestQaRequests.Event(
                    Guid.CreateVersion7(), key, 1, producerId: shard, attemptNo: 1, type: "test.started", status: null),
                IngestQaRequests.Event(
                    Guid.CreateVersion7(), key, 2, producerId: shard, attemptNo: 2, status: "passed")));
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where run_id = '{run:D}' and job_id is null")).ShouldBe(2);
        await world.CollectAsync(run);
        await world.CloseSlotAsync(run, shard, 2, 2);

        var outcome = await world.ReconcileAsync(run);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared, Describe(outcome));
        var comparison = outcome.Comparison.ShouldNotBeNull();
        comparison.Missing.ShouldContain(missing =>
            missing.Code == ReconcileMissingCodes.UnknownStatus && missing.Detail == "null_status=0;unfinished=1");
        (await world.RevisionSummaryAsync(run)).ShouldStartWith("incomplete|");
    }

    /// <summary>
    /// Mutant-killer: a later epoch finishing the same test with a LOWER attempt number than the dead holder's start
    /// must not settle it. Removing <c>f.attempt_no &gt; st.attempt_no</c> from the epoch anti-join makes this case
    /// complete instead of incomplete, so it turns red.
    /// </summary>
    [Fact]
    public async Task LaterEpochFinishOfLowerAttempt_StaysIncomplete()
    {
        var seed = await SeedTakeoverAsync();
        await using var world = seed.World;
        var key0 = seed.Plan[0].ExecutionKey;
        var key1 = seed.Plan[1].ExecutionKey;
        (await world.PostAgentEventsAsync(
            seed.HolderA,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 1, seed.Job, seed.First.Epoch, seed.Shard, attemptNo: 2,
                type: "test.started", status: null))).Status.ShouldBe(HttpStatusCode.OK);

        var second = await TakeOverAsync(seed);
        second.AttemptOffset.ShouldBe(2, "A's attempt 2 is the highest stored for the shard");
        (await world.PostAgentEventsAsync(
            seed.HolderB,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 1, seed.Job, second.Epoch, seed.Shard, attemptNo: 1,
                status: "passed"),
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key1, 2, seed.Job, second.Epoch, seed.Shard, attemptNo: 2,
                type: "test.started", status: null),
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key1, 3, seed.Job, second.Epoch, seed.Shard, attemptNo: 2,
                status: "passed"))).Status.ShouldBe(HttpStatusCode.OK);
        var finalized = await FinalizeAsAgentAsync(world, seed.HolderB, seed.Run, second, lastSequence: 3, count: 3);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        await world.CollectAsync(seed.Run);

        var outcome = await world.ReconcileAsync(seed.Run);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared, Describe(outcome));
        var comparison = outcome.Comparison.ShouldNotBeNull();
        comparison.Missing.ShouldContain(missing =>
            missing.Code == ReconcileMissingCodes.UnknownStatus && missing.Detail == "null_status=0;unfinished=1");
        (await world.RevisionSummaryAsync(seed.Run)).ShouldStartWith("incomplete|");
    }

    /// <summary>
    /// Negative: holder A's own late finish of its own attempt (same attempt number the live start carries) arrives
    /// after takeover, so it is stored stale and must not settle the live start.
    /// </summary>
    [Fact]
    public async Task AgentEpoch_DeadHolderLateFinishOfItsOwnAttempt_StaysIncomplete()
    {
        var seed = await SeedTakeoverAsync();
        await using var world = seed.World;
        var key0 = seed.Plan[0].ExecutionKey;
        (await world.PostAgentEventsAsync(
            seed.HolderA,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 1, seed.Job, seed.First.Epoch, seed.Shard, attemptNo: 1,
                type: "test.started", status: null))).Status.ShouldBe(HttpStatusCode.OK);

        var second = await TakeOverAsync(seed);
        (await world.PostAgentEventsAsync(
            seed.HolderA,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 2, seed.Job, seed.First.Epoch, seed.Shard, attemptNo: 1,
                status: "passed"))).Status.ShouldBe(HttpStatusCode.OK, "a late finish is stored as stale evidence");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where run_id = '{seed.Run:D}' and stale")).ShouldBe(1);
        var finalized = await FinalizeAsAgentAsync(world, seed.HolderB, seed.Run, second, lastSequence: 0, count: 0);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        await world.CollectAsync(seed.Run);

        var outcome = await world.ReconcileAsync(seed.Run);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared, Describe(outcome));
        var comparison = outcome.Comparison.ShouldNotBeNull();
        comparison.Missing.ShouldContain(missing =>
            missing.Code == ReconcileMissingCodes.UnknownStatus && missing.Detail == "null_status=0;unfinished=1");
        (await world.RevisionSummaryAsync(seed.Run)).ShouldStartWith("incomplete|");
    }

    /// <summary>
    /// The reconcile statement on a run with 20,000 events still reads the run through
    /// <c>event_run_producer_sequence_key</c> and plans the epoch anti-join as a join, never as a per-row SubPlan on
    /// <c>event</c>. The run owns a dedicated database so ANALYZE sees only this case's rows.
    /// </summary>
    [Fact]
    public async Task ObservedEventsAggregate_20kEvents_NoPerRowSubplanOnEvent()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(database: owned.Name);
        var runId = world.RunId;
        await SetRunStateAsync(world, runId, "collecting");
        await CloseSlotAsync(world, runId, Producer, declaredLastSequence: 20_000, declaredCount: 20_000);
        await StoreBulkMixedEventsAsync(world, runId, count: 20_000);

        // Twenty further runs of the same tenant with 20,000 events each, so this run's rows are 4.8 % of the table and
        // the planner chooses between the index and a sequential scan on selectivity, not on a tiny table.
        for (var index = 0; index < 20; index++)
        {
            var otherRunId = await RunRowSeeder.SeedRunAsync(_fixture, world.Database, world.Org);
            await IngestTestWorld.SeedSlotsAsync(_fixture, world.Database, world.Org, otherRunId, 1, boundOwnerId: null);
            await StoreBulkEventsAsync(world, otherRunId, count: 20_000);
        }

        (await world.CountAsync("event", $"org_id = '{world.Org:D}'")).ShouldBe(420_000);
        await _fixture.ExecuteAsync(world.Database, "analyze public.event");
        await _fixture.ExecuteAsync(world.Database, "analyze public.producer_slot");

        var outcome = await ReconcileAsync(world, runId);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared, Describe(outcome));

        var plan = string.Join(
            Environment.NewLine,
            await ExplainAsync(
                world,
                ReconcileSql.ObservedEvents,
                [("org_id", (object)world.Org), ("run_id", (object)runId)]));

        plan.ShouldContain("event_run_producer_sequence_key", customMessage: plan);
        Regex.IsMatch(plan, @"Seq Scan on (public\.)?event\b").ShouldBeFalse(plan);
        plan.ShouldContain("Anti Join", customMessage: plan);
        plan.ShouldNotContain("SubPlan", customMessage: plan);
    }

    /// <summary>
    /// Stores <paramref name="count"/> events of one producer in ONE statement, alternating <c>test.started</c> and
    /// <c>test.finished</c> so the unfinished lookup has both sides to plan over.
    /// </summary>
    private async Task StoreBulkMixedEventsAsync(IngestTestWorld world, Guid runId, long count)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        (await scope.ExecuteAsync(
            """
            insert into public.event
              (id, org_id, run_id, event_id, producer_id, sequence, execution_key, attempt_no, type,
               normalized_status, payload_hash)
            select gen_random_uuid(), @org_id, @run_id, gen_random_uuid(), @producer_id, s,
                   md5(s::text) || md5((s + 1)::text), 1,
                   case when s % 2 = 0 then 'test.started' else 'test.finished' end,
                   case when s % 2 = 0 then null else 'passed' end,
                   'sha256:' || md5(s::text) || md5((s + 1)::text)
              from generate_series(1, @count::bigint) as s
            """,
            ("org_id", world.Org),
            ("run_id", runId),
            ("producer_id", Producer),
            ("count", count))).ShouldBe((int)count);
        await scope.CommitAsync();
    }
}
