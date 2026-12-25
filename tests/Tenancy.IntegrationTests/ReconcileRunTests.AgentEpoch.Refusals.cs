// The finishes that must NOT settle an agent's earlier start, one per condition of the epoch anti-join that the other
// cases do not isolate, and the plan of that anti-join on a run whose starts it actually settles.
using System.Net;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ReconcileRunTests
{
    /// <summary>
    /// Holder A starts a test and dies, holder B claims and dies too, B's higher attempt arrives after its lease ended:
    /// it comes from a later lease than the start, so only its <c>stale</c> flag keeps the start unfinished.
    /// </summary>
    [Fact]
    public async Task AgentEpoch_StaleHigherAttemptFinishFromLaterLease_StaysIncomplete()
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
        await world.SetLeaseEndAsync(second.LeaseId, TimeSpan.FromSeconds(-5));
        var third = Claimed(await world.ClaimAsync(seed.HolderA));
        third.Epoch.ShouldBe(3);
        (await world.PostAgentEventsAsync(
            seed.HolderB,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 1, seed.Job, second.Epoch, seed.Shard, attemptNo: 2,
                status: "passed"))).Status.ShouldBe(HttpStatusCode.OK, "a late finish is stored as stale evidence");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where run_id = '{seed.Run:D}' and stale and epoch = 2")).ShouldBe(1);

        await AssertStaysUnfinishedAsync(seed, seed.HolderA, third, lastSequence: 0, count: 0);
    }

    /// <summary>
    /// One lease starts attempt 1, never finishes it and finishes attempt 2: nothing moved past the start's lease, so
    /// it stays unfinished as before.
    /// </summary>
    [Fact]
    public async Task AgentEpoch_HigherAttemptFinishOfTheSameLease_StaysIncomplete()
    {
        var seed = await SeedTakeoverAsync();
        await using var world = seed.World;
        var key0 = seed.Plan[0].ExecutionKey;
        (await world.PostAgentEventsAsync(
            seed.HolderA,
            seed.Run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 1, seed.Job, seed.First.Epoch, seed.Shard, attemptNo: 1,
                type: "test.started", status: null),
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key0, 2, seed.Job, seed.First.Epoch, seed.Shard, attemptNo: 2,
                status: "passed"))).Status.ShouldBe(HttpStatusCode.OK);

        await AssertStaysUnfinishedAsync(seed, seed.HolderA, seed.First, lastSequence: 2, count: 2);
    }

    /// <summary>
    /// The plan where the epoch anti-join does the work: 10,000 starts of lease 1 that only lease 2's higher attempt
    /// settles. A nested loop there would rescan the run's events once per start.
    /// </summary>
    [Fact]
    public async Task ObservedEventsAggregate_TakeoverRun20kEvents_AntiJoinsAreNeverNestedLoops()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: owned.Name);
        var pool = await world.SeedPoolAsync(cap: 1);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        await world.SeedSlotAsync(run, shard);
        await StoreTakeoverEventsAsync(world, run, job, shard, count: 20_000);

        // Twenty CI runs of the same tenant, so the measured run is a small part of the table.
        for (var index = 0; index < 20; index++)
        {
            var other = await world.SeedRunAsync();
            await world.SeedSlotAsync(other, shard);
            await StoreTakeoverEventsAsync(world, other, jobId: null, shard, count: 20_000);
        }

        await _fixture.ExecuteAsync(world.Database, "analyze public.event");

        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var command = connection.CreateCommand();
        command.CommandText = "explain (format text) " + ReconcileSql.ObservedEvents;
        command.Parameters.AddWithValue("org_id", world.Org);
        command.Parameters.AddWithValue("run_id", run);
        var lines = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(Token))
        {
            while (await reader.ReadAsync(Token))
            {
                lines.Add(reader.GetString(0));
            }
        }

        var plan = string.Join(Environment.NewLine, lines);
        plan.ShouldContain("Anti Join", customMessage: plan);
        plan.ShouldNotContain("Nested Loop Anti Join", customMessage: plan);
        plan.ShouldNotContain("SubPlan", customMessage: plan);
    }

    /// <summary>The lease holder's finalize, then a reconcile that still counts one unfinished start.</summary>
    private static async Task AssertStaysUnfinishedAsync(
        TakeoverSeed seed, LeaseAgent holder, ClaimedWithOffset claim, long lastSequence, int count)
    {
        var finalized = await FinalizeAsAgentAsync(seed.World, holder, seed.Run, claim, lastSequence, count);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        await seed.World.CollectAsync(seed.Run);

        var outcome = await seed.World.ReconcileAsync(seed.Run);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared, Describe(outcome));
        outcome.Comparison.ShouldNotBeNull().Missing.ShouldContain(missing =>
            missing.Code == ReconcileMissingCodes.UnknownStatus && missing.Detail == "null_status=0;unfinished=1");
        (await seed.World.RevisionSummaryAsync(seed.Run)).ShouldStartWith("incomplete|");
    }

    /// <summary>
    /// Stores <paramref name="count"/> events in one statement, two per test: a start at attempt 1 and a passing finish
    /// at attempt 2. With a job the start belongs to lease 1 and the finish to lease 2; without one they are CI events.
    /// </summary>
    private async Task StoreTakeoverEventsAsync(
        JobLeaseWorld world, Guid runId, Guid? jobId, string producerId, long count)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        (await scope.ExecuteAsync(
            """
            insert into public.event
              (id, org_id, run_id, event_id, producer_id, sequence, job_id, epoch, execution_key, attempt_no, type,
               normalized_status, payload_hash)
            select gen_random_uuid(), @org_id, @run_id, gen_random_uuid(), @producer_id, s,
                   nullif(@job_id, '')::uuid,
                   case when @job_id = '' then null when s % 2 = 1 then 1 else 2 end,
                   md5(((s + 1) / 2)::text) || md5(((s + 1) / 2)::text),
                   case when s % 2 = 1 then 1 else 2 end,
                   case when s % 2 = 1 then 'test.started' else 'test.finished' end,
                   case when s % 2 = 1 then null else 'passed' end,
                   'sha256:' || md5(s::text) || md5((s + 1)::text)
              from generate_series(1, @count::bigint) as s
            """,
            ("org_id", world.Org),
            ("run_id", runId),
            ("producer_id", producerId),
            ("job_id", jobId?.ToString("D") ?? string.Empty),
            ("count", count))).ShouldBe((int)count);
        await scope.CommitAsync();
    }
}
