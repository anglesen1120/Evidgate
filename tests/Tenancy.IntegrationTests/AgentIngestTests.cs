using System.Net;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Agent ingest through the real host and a real PostgreSQL: an agent writes only for the job lease it holds, a
/// superseded epoch stays evidence, refusals tell nothing about a run it did not lease, and CI keeps its path.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class AgentIngestTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly TenancyHostPool _hosts = hosts;

    private Task<JobLeaseWorld> StartAsync() => JobLeaseWorld.StartAsync(_fixture, _hosts);

    [Fact]
    public async Task Events_LeasedAgent_LiveBatch_AcceptedStoredAndAttempted()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 2);
        await world.SeedSlotAsync(run, shard);
        var held = await world.ClaimLeaseAsync(agent);

        var answer = await world.PostAgentEventsAsync(
            agent,
            run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[0].ExecutionKey, 1, job, held.Epoch, shard),
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), plan[1].ExecutionKey, 2, job, held.Epoch, shard, status: "failed"));

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        IngestQaRequests.Acks(answer).Count.ShouldBe(2);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where org_id = '{world.Org:D}' and run_id = '{run:D}' "
            + $"and job_id = '{job:D}' and epoch = 1 and not stale")).ShouldBe(2);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.case_attempt where org_id = '{world.Org:D}' and job_id = '{job:D}'"))
            .ShouldBe(2);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.case_attempt where org_id = '{world.Org:D}' and run_id = '{run:D}' "
            + "and attempt_no = 1 and raw_status is not null")).ShouldBe(2);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where run_id = '{run:D}' and stale")).ShouldBe(0);
        (await world.ScalarAsync<long>(
            $"select last_sequence from public.producer_slot where run_id = '{run:D}' and producer_id = '{shard}'"))
            .ShouldBe(2);
    }

    [Fact]
    public async Task Events_ExpiredLeaseStaleBatch_AcceptedWithoutAttemptsOrSlotAdvance()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 2);
        await world.SeedSlotAsync(run, shard);
        var lease = await world.ClaimLeaseAsync(first);
        await world.SetLeaseEndAsync(lease.LeaseId, TimeSpan.FromSeconds(-5));
        var taken = await world.ClaimLeaseAsync(second);
        taken.Epoch.ShouldBe(2);

        var stale = await world.PostAgentEventsAsync(
            first,
            run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[0].ExecutionKey, 99, job, 1, shard),
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[1].ExecutionKey, 100, job, 1, shard));

        stale.Status.ShouldBe(HttpStatusCode.OK, stale.ErrorMessage);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where run_id = '{run:D}' and stale and epoch = 1")).ShouldBe(2);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.case_attempt where run_id = '{run:D}'")).ShouldBe(0);
        (await world.ScalarAsync<long>(
            $"select last_sequence from public.producer_slot where run_id = '{run:D}' and producer_id = '{shard}'"))
            .ShouldBe(0, "a stale batch never advances the slot");

        var live = await world.PostAgentEventsAsync(
            second,
            run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[0].ExecutionKey, 1, job, 2, shard),
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), plan[1].ExecutionKey, 2, job, 2, shard, type: "test.started", status: null));

        live.Status.ShouldBe(HttpStatusCode.OK, live.ErrorMessage);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.case_attempt where org_id = '{world.Org:D}' and job_id = '{job:D}'"))
            .ShouldBe(1, "only the live finished event records an attempt");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where run_id = '{run:D}' and not stale and epoch = 2")).ShouldBe(2);
        (await world.ScalarAsync<long>(
            $"select last_sequence from public.producer_slot where run_id = '{run:D}' and producer_id = '{shard}'"))
            .ShouldBe(2);
    }

    [Fact]
    public async Task Reconcile_StaleBatch_LeavesCompletenessAndMissingAsLiveOnlyTwin()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var (run, job, shard, plan) = await SeedPlannedRunAsync(world, first);
        var lease = await world.ClaimLeaseAsync(first);
        await world.SetLeaseEndAsync(lease.LeaseId, TimeSpan.FromSeconds(-5));
        _ = await world.ClaimLeaseAsync(second);

        (await world.PostAgentEventsAsync(
            first,
            run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[0].ExecutionKey, 99, job, 1, shard),
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[1].ExecutionKey, 100, job, 1, shard)))
            .Status.ShouldBe(HttpStatusCode.OK, "stale evidence is stored");
        (await world.PostAgentEventsAsync(
            second,
            run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[0].ExecutionKey, 1, job, 2, shard),
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), plan[1].ExecutionKey, 2, job, 2, shard, type: "test.started", status: null)))
            .Status.ShouldBe(HttpStatusCode.OK, "live evidence is stored");

        var twinPool = await world.SeedPoolAsync();
        var twinAgent = await world.SeedAgentAsync(twinPool);
        var (twinRun, twinJob, twinShard, twinPlan) = await SeedPlannedRunAsync(world, twinAgent);
        _ = await world.ClaimLeaseAsync(twinAgent);
        (await world.PostAgentEventsAsync(
            twinAgent,
            twinRun,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), twinPlan[0].ExecutionKey, 1, twinJob, 1, twinShard),
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), twinPlan[1].ExecutionKey, 2, twinJob, 1, twinShard, type: "test.started",
                status: null))).Status.ShouldBe(HttpStatusCode.OK);

        await world.CollectAsync(run);
        await world.CollectAsync(twinRun);
        await world.CloseSlotAsync(run, shard, 2, 2);
        await world.CloseSlotAsync(twinRun, twinShard, 2, 2);
        var outcome = await world.ReconcileAsync(run);
        var twinOutcome = await world.ReconcileAsync(twinRun);

        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared);
        twinOutcome.Disposition.ShouldBe(ReconcileDisposition.Compared);
        var summary = await world.RevisionSummaryAsync(run);
        summary.ShouldBe(await world.RevisionSummaryAsync(twinRun));
        summary.ShouldNotBeNull();
        summary.ShouldNotBe("complete|{}", "the live unfinished start stays missing despite the stale finish");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.case_attempt where org_id = '{world.Org:D}' and run_id = '{run:D}'"))
            .ShouldBe(1, "the stale finish wrote no attempt");
    }

    [Fact]
    public async Task Events_JobNotHeldByCaller_FiveVariants_SameNotFoundWithoutSideEffects()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var holder = await world.SeedAgentAsync(pool);
        var samePool = await world.SeedAgentAsync(pool);
        var otherPool = await world.SeedPoolAsync();
        var otherPoolAgent = await world.SeedAgentAsync(otherPool);
        var foreignPool = await world.SeedPoolAsync(org: world.ForeignOrg);
        var foreignAgent = await world.SeedAgentAsync(foreignPool);
        var run = await world.SeedRunAsync();
        var otherRun = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 1);
        await world.SeedSlotAsync(run, shard);
        _ = await world.ClaimLeaseAsync(holder);

        var cases = new (LeaseAgent Agent, Guid Run, Guid Job, string Label)[]
        {
            (samePool, run, job, "same pool, never held"),
            (otherPoolAgent, run, job, "other pool"),
            (foreignAgent, run, job, "other org"),
            (holder, run, Guid.CreateVersion7(), "unknown job"),
            (holder, otherRun, job, "job of another run"),
        };
        var bodies = new List<string>(cases.Length);
        foreach (var (agent, targetRun, targetJob, label) in cases)
        {
            var answer = await world.PostAgentEventsAsync(
                agent, targetRun, JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[0].ExecutionKey, 1, targetJob, 1, shard));
            answer.Status.ShouldBe(HttpStatusCode.NotFound, label);
            answer.ErrorCode.ShouldBe("not_found", label);
            bodies.Add(JobLeaseWorld.RefusalOf(answer));
        }

        bodies.Distinct(StringComparer.Ordinal).Count().ShouldBe(1, "every non-held job answers the same 404 body");
        (await world.ScalarAsync<long>($"select count(*) from public.event where run_id = '{run:D}'")).ShouldBe(0);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.producer_slot where run_id = '{run:D}' and producer_id = '{shard}' "
            + "and bound_token_jti is not null")).ShouldBe(0);
    }

    [Fact]
    public async Task Events_AgentEnvelopeViolations_Returns422EventDetails()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 1, other: 1, otherShard: "shard-99");
        await world.SeedSlotAsync(run, shard);
        var held = await world.ClaimLeaseAsync(agent);
        var key = plan[0].ExecutionKey;

        var withoutJob = JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), key, 1, job, held.Epoch, shard);
        withoutJob.Remove("job_id");
        await ExpectDetailAsync(world, agent, run, withoutJob, "/events/0/job_id", "required");

        var withoutEpoch = JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), key, 1, job, held.Epoch, shard);
        withoutEpoch.Remove("epoch");
        await ExpectDetailAsync(world, agent, run, withoutEpoch, "/events/0/epoch", "required");

        await ExpectDetailAsync(
            world, agent, run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), key, 1, job, 7, shard),
            "/events/0/epoch", "epoch_not_held");
        await ExpectDetailAsync(
            world, agent, run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), key, 1, job, held.Epoch, "shard-2"),
            "/events/0/producer_id", "producer_not_job_shard");

        var otherHalf = JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), key, 2, job, held.Epoch, shard);
        otherHalf.Remove("job_id");
        var mixed = await world.PostAgentEventsAsync(
            agent, run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), key, 3, job, held.Epoch, shard),
            otherHalf);
        mixed.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, mixed.ErrorMessage);
        mixed.ErrorCode.ShouldBe("event_invalid");

        var otherShard = await world.PostAgentEventsAsync(
            agent, run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[1].ExecutionKey, 4, job, held.Epoch, shard));
        otherShard.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, otherShard.ErrorMessage);
        otherShard.ErrorCode.ShouldBe("unknown_execution_key");
        var detail = IngestQaRequests.Details(otherShard).ShouldHaveSingleItem();
        detail.GetProperty("path").GetString().ShouldBe("/events");
        detail.GetProperty("reason").GetString().ShouldBe("execution_key_other_shard");

        (await world.ScalarAsync<long>($"select count(*) from public.event where run_id = '{run:D}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Events_CiJobIdOrAgentFirstSendCarrier_RefusedWithoutRowsOrBinding()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 1, other: 1, otherShard: "shard-2");
        await world.SeedSlotAsync(run, shard);
        await world.SeedSlotAsync(run, "shard-2");
        var held = await world.ClaimLeaseAsync(agent);

        var (ci, _) = await world.CiClientAsync();
        using var ciClient = ci;
        var named = JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[0].ExecutionKey, 1, job, 1, "shard-2");
        var refused = await IngestQaRequests.PostEventsAsync(ciClient, run, IngestQaRequests.Batch(named));
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.ErrorMessage);
        refused.ErrorCode.ShouldBe("event_invalid");
        var detail = IngestQaRequests.Details(refused).ShouldHaveSingleItem();
        detail.GetProperty("path").GetString().ShouldBe("/events/0/job_id");
        detail.GetProperty("reason").GetString().ShouldBe("not_allowed");

        var plain = IngestQaRequests.Event(Guid.CreateVersion7(), plan[1].ExecutionKey, 1, "shard-2");
        var accepted = await IngestQaRequests.PostEventsAsync(ciClient, run, IngestQaRequests.Batch(plain));
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);

        var carrier = JobLeaseWorld.AgentEvent(
            Guid.CreateVersion7(), plan[0].ExecutionKey, 1, job, held.Epoch, shard, type: "run.log", status: null);
        carrier["ext"] = new { schema = "playwright/1", capability = "opaque" };
        var refusedAgent = await world.PostAgentEventsAsync(agent, run, carrier);
        refusedAgent.Status.ShouldBe(HttpStatusCode.Forbidden, refusedAgent.ErrorMessage);
        refusedAgent.ErrorCode.ShouldBe("permission_denied");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where run_id = '{run:D}' and job_id = '{job:D}'")).ShouldBe(0);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.producer_slot where run_id = '{run:D}' and producer_id = '{shard}' "
            + "and bound_token_jti is not null")).ShouldBe(0, "a refused carrier leaves the slot unbound");
    }

    private static async Task<(Guid Run, Guid Job, string Shard, IReadOnlyList<PlannedExecutionRow> Plan)>
        SeedPlannedRunAsync(JobLeaseWorld world, LeaseAgent agent, int inShard = 2)
    {
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(agent.PoolId, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: inShard);
        await world.SeedSlotAsync(run, shard);
        return (run, job, shard, plan);
    }

    private static async Task ExpectDetailAsync(
        JobLeaseWorld world,
        LeaseAgent agent,
        Guid run,
        Dictionary<string, object?> envelope,
        string path,
        string reason)
    {
        var answer = await world.PostAgentEventsAsync(agent, run, envelope);
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("event_invalid");
        var detail = IngestQaRequests.Details(answer).ShouldHaveSingleItem();
        detail.GetProperty("path").GetString().ShouldBe(path);
        detail.GetProperty("reason").GetString().ShouldBe(reason);
        IngestQaRequests.IndexOf(detail).ShouldBe(0);
    }
}
