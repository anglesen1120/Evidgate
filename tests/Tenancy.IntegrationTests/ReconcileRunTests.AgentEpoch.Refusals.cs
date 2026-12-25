// The finishes that must NOT settle an agent's earlier start, one per condition of the later-lease rule that the other
// cases do not isolate.
using System.Net;
using Evidgate.Modules.Orchestrator.Application.Runs;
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
}
