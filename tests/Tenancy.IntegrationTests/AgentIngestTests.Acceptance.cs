using System.Globalization;
using System.Net;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The accepted agent evidence stories end to end through HTTP and the real database: stale evidence after the
/// sweep, reconcile equivalence with CI, and a sweep, heartbeat and ingest race on one expired lease.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class AgentIngestTests
{
    [Fact]
    public async Task Events_SweptExpiredLease_StaleBatchStoredWithoutAttemptsOrSlotAdvance()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var (run, job, shard, plan) = await SeedPlannedRunAsync(world, first, inShard: 2);
        var lease = await world.ClaimLeaseAsync(first);
        await world.SetLeaseEndAsync(lease.LeaseId, TimeSpan.FromSeconds(-5));
        await world.OrgSweepHandler().SweepOrganizationAsync(world.Org, TestContext.Current.CancellationToken);
        (await world.JobAsync(job)).State.ShouldBe("queued");
        (await world.JobAsync(job)).Epoch.ShouldBe(lease.Epoch);

        var stale = await world.PostAgentEventsAsync(
            first,
            run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[0].ExecutionKey, 99, job, lease.Epoch, shard, status: "failed"),
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[1].ExecutionKey, 100, job, lease.Epoch, shard, type: "test.started", status: null));

        stale.Status.ShouldBe(HttpStatusCode.OK, stale.ErrorMessage);
        IngestQaRequests.Acks(stale).Count.ShouldBe(2);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where job_id = '{job:D}' and stale and epoch = {lease.Epoch}")).ShouldBe(2);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.case_attempt where job_id = '{job:D}'")).ShouldBe(0);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.incident where run_id = '{run:D}'")).ShouldBe(0);
        (await world.ScalarAsync<long>(
            $"select last_sequence from public.producer_slot where run_id = '{run:D}' and producer_id = '{shard}'"))
            .ShouldBe(0);
        (await world.JobAsync(job)).State.ShouldBe("queued");
        (await world.JobAsync(job)).Epoch.ShouldBe(lease.Epoch);

        var taken = await world.ClaimLeaseAsync(second);
        taken.JobId.ShouldBe(job);
        taken.Epoch.ShouldBe(lease.Epoch + 1);
        var live = await world.PostAgentEventsAsync(
            second,
            run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[1].ExecutionKey, 1, job, taken.Epoch, shard));
        live.Status.ShouldBe(HttpStatusCode.OK, live.ErrorMessage);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.case_attempt where job_id = '{job:D}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Reconcile_SweptStaleFailedBatch_EqualsEmptyTwinWithoutIncidentOrAttempt()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var (run, job, shard, plan) = await SeedPlannedRunAsync(world, first, inShard: 2);
        var lease = await world.ClaimLeaseAsync(first);
        await world.SetLeaseEndAsync(lease.LeaseId, TimeSpan.FromSeconds(-5));
        await world.OrgSweepHandler().SweepOrganizationAsync(world.Org, TestContext.Current.CancellationToken);
        var stale = await world.PostAgentEventsAsync(
            first,
            run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[0].ExecutionKey, 1, job, lease.Epoch, shard, status: "failed"),
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[1].ExecutionKey, 2, job, lease.Epoch, shard, type: "test.started", status: null));
        stale.Status.ShouldBe(HttpStatusCode.OK, stale.ErrorMessage);

        var twinAgent = await world.SeedAgentAsync(pool);
        var (twinRun, _, twinShard, _) = await SeedPlannedRunAsync(world, twinAgent, inShard: 2);
        await world.CollectAsync(run);
        await world.CollectAsync(twinRun);
        await world.CloseSlotAsync(run, shard, 0, 0);
        await world.CloseSlotAsync(twinRun, twinShard, 0, 0);
        var outcome = await world.ReconcileAsync(run);
        var twinOutcome = await world.ReconcileAsync(twinRun);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared);
        twinOutcome.Disposition.ShouldBe(ReconcileDisposition.Compared);

        var summary = await RevisionLineAsync(world, run);
        var twin = await RevisionLineAsync(world, twinRun);
        summary.ShouldNotBeNull();
        twin.ShouldNotBeNull();
        summary.ShouldBe(twin);
        summary.ShouldNotBe("complete|{}|null");
        (await world.ScalarAsync<long>($"select count(*) from public.case_attempt where run_id = '{run:D}'")).ShouldBe(0);
        (await world.ScalarAsync<long>($"select count(*) from public.incident where run_id = '{run:D}'")).ShouldBe(0);
        (await world.ScalarAsync<long>($"select count(*) from public.incident where run_id = '{twinRun:D}'")).ShouldBe(0);
    }

    [Fact]
    public async Task AgentLedRun_WithLeaseEventsAndFinalize_ReconcilesSameAsCiTwin()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var (run, job, shard, plan) = await SeedPlannedRunAsync(world, agent, inShard: 2);
        var held = await world.ClaimLeaseAsync(agent);
        var accepted = await world.PostAgentEventsAsync(
            agent,
            run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[0].ExecutionKey, 1, job, held.Epoch, shard),
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[1].ExecutionKey, 2, job, held.Epoch, shard));
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);

        var twinRun = await world.SeedRunAsync();
        const string TwinShard = "shard-7";
        var twinPlan = await world.SeedPlanAsync(twinRun, TwinShard, inShard: 2);
        await world.SeedSlotAsync(twinRun, TwinShard);
        var (ci, _) = await world.CiClientAsync();
        using var ciClient = ci;
        var ciAccepted = await IngestQaRequests.PostEventsAsync(
            ciClient,
            twinRun,
            IngestQaRequests.Batch(
                IngestQaRequests.Event(Guid.CreateVersion7(), twinPlan[0].ExecutionKey, 1, producerId: TwinShard),
                IngestQaRequests.Event(Guid.CreateVersion7(), twinPlan[1].ExecutionKey, 2, producerId: TwinShard)));
        ciAccepted.Status.ShouldBe(HttpStatusCode.OK, ciAccepted.ErrorMessage);

        var agentFinalized = await FinalizeDeclaredAsync(
            world, agent, run, shard, ShardIndex(shard), 2, 2, await world.ManifestHashAsync(run));
        agentFinalized.Status.ShouldBe(HttpStatusCode.Accepted, agentFinalized.ErrorMessage);
        var ciFinalized = await FinalizeAsCiAsync(
            ciClient, twinRun, TwinShard, 7, 2, 2, await world.ManifestHashAsync(twinRun));
        ciFinalized.Status.ShouldBe(HttpStatusCode.Accepted, ciFinalized.ErrorMessage);
        await world.CollectAsync(run);
        await world.CollectAsync(twinRun);
        var outcome = await world.ReconcileAsync(run);
        var twinOutcome = await world.ReconcileAsync(twinRun);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared);
        twinOutcome.Disposition.ShouldBe(ReconcileDisposition.Compared);
        var summary = await world.RevisionSummaryAsync(run);
        summary.ShouldBe("complete|{}");
        summary.ShouldBe(await world.RevisionSummaryAsync(twinRun));
    }

    [Fact]
    public async Task Events_SweepHeartbeatAndIngestRace_StaleStoredLeaseExpiredOnceAndBeat409()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 1);
        await world.SeedSlotAsync(run, shard);
        var held = await world.ClaimLeaseAsync(agent);
        var beatBefore = await world.HeartbeatAsync(agent, job, held.LeaseId, held.Epoch, "running");
        beatBefore.Status.ShouldBe(HttpStatusCode.OK, beatBefore.ErrorMessage);
        await world.SetLeaseEndAsync(held.LeaseId, TimeSpan.FromSeconds(-5));

        var sweep = world.OrgSweepHandler().SweepOrganizationAsync(world.Org, TestContext.Current.CancellationToken);
        var beat = world.HeartbeatAsync(agent, job, held.LeaseId, held.Epoch, "running");
        var ingest = world.PostAgentEventsAsync(
            agent,
            run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[0].ExecutionKey, 1, job, held.Epoch, shard));
        await Task.WhenAll(sweep, beat, ingest);

        // A fire that meets a job row another writer holds leaves it for the next one.
        await world.OrgSweepHandler().SweepOrganizationAsync(world.Org, TestContext.Current.CancellationToken);

        var beatAnswer = await beat;
        var ingestAnswer = await ingest;
        beatAnswer.Status.ShouldBe(HttpStatusCode.Conflict, beatAnswer.ErrorMessage);
        beatAnswer.ErrorCode.ShouldBe("stale_lease");
        ingestAnswer.Status.ShouldBe(HttpStatusCode.OK, ingestAnswer.ErrorMessage);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where job_id = '{job:D}' and stale and epoch = {held.Epoch}")).ShouldBe(1);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.case_attempt where job_id = '{job:D}'")).ShouldBe(0);
        (await world.ScalarAsync<long>(
            $"select last_sequence from public.producer_slot where run_id = '{run:D}' and producer_id = '{shard}'"))
            .ShouldBe(0);
        var after = await world.JobAsync(job);
        after.State.ShouldBe("queued");
        after.Epoch.ShouldBe(held.Epoch);
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("expired");
        (await world.AuditCountAsync("job.lease_expire", job)).ShouldBe(1);
    }

    private static int ShardIndex(string shard) =>
        int.Parse(shard["shard-".Length..], CultureInfo.InvariantCulture);

    private static Task<string> RevisionLineAsync(JobLeaseWorld world, Guid runId) =>
        world.ScalarAsync<string>(
            "select completeness::text || '|' || missing::text || '|' || coalesce(outcome, 'null') "
            + $"from public.evidence_revision where org_id = '{world.Org:D}' and run_id = '{runId:D}' "
            + "order by revision_no desc limit 1");

    private static Task<ApiAnswer> FinalizeDeclaredAsync(
        JobLeaseWorld world,
        LeaseAgent agent,
        Guid runId,
        string producerId,
        int shardIndex,
        long lastSequence,
        int count,
        string manifestHash) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{runId:D}/finalize",
            JobLeaseWorld.As(agent),
            new
            {
                producer_id = producerId,
                shard = shardIndex,
                last_sequence = lastSequence,
                count = count,
                manifest_hash = manifestHash,
            },
            NewKey());

    private static Task<ApiAnswer> FinalizeAsCiAsync(
        HttpClient client,
        Guid runId,
        string producerId,
        int shardIndex,
        long lastSequence,
        int count,
        string manifestHash) =>
        client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{runId:D}/finalize",
            _ => { },
            new
            {
                producer_id = producerId,
                shard = shardIndex,
                last_sequence = lastSequence,
                count = count,
                manifest_hash = manifestHash,
            },
            NewKey());
}
