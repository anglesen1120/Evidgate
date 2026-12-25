using System.Net;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// An expired lease of a job whose producer slot is already closed: the claim's lazy expiry ends the job finished,
/// never requeues or loses it, and the run reconciles from the first holder's evidence.
/// </summary>
public sealed partial class JobClaimTests
{
    [Fact]
    public async Task Claim_ExpiredLeaseOfFinalizedJob_AnswersNoJobEndsFinishedAndRunReconciles()
    {
        await using var world = await StartAsync();
        var (pool, holder, contender) = await TwoAgentsAsync(world);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 2);
        await world.SeedSlotAsync(run, shard);
        await world.PinPlannedCasesPolicyAsync(run);
        var held = await world.ClaimNextAsync(holder, run, job);
        await world.EndingEmitPassedAsync(holder, run, job, shard, held.Epoch, plan);
        var finalized = await world.FinalizeHeldAsync(holder, run, job, lastSequence: 2, count: 2);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        (await world.SlotClosedByJobAsync(job)).ShouldBeTrue();
        await world.SetLeaseEndAsync(held.LeaseId, TimeSpan.FromSeconds(-5));

        var next = await world.ClaimAsync(contender);

        next.Status.ShouldBe(HttpStatusCode.OK, next.ErrorMessage);
        HeartbeatSteps.ClaimedJob(next).HasValue.ShouldBeFalse("a closed slot's job is never handed out again");
        var after = await world.JobAsync(job);
        after.State.ShouldBe("finished");
        after.Epoch.ShouldBe(held.Epoch, "an expiry never raises the epoch");
        (await world.FinishReasonAsync(job)).ShouldBe(string.Empty);
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("expired");
        (await world.AuditAsync("job.lease_expire", job)).ShouldBe(1);
        (await world.CountAsync(
            $"""
             select count(*) from public.audit_log
              where action = 'job.lease_expire' and object_id = '{job:D}'
                and metadata->>'state' = 'finished' and metadata->>'source' = 'claim'
                and metadata->>'holder_id' = '{holder.IdentityId:D}'
             """)).ShouldBe(1);
        (await world.AuditAsync("job.lose", job)).ShouldBe(0);

        await world.CollectAsync(run);
        var outcome = await world.ReconcileAsync(run);

        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared);
        (await world.RevisionSummaryAsync(run)).ShouldBe("complete|{}");
        (await world.RunStateAsync(run)).ShouldBe("complete");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where run_id = '{run:D}' and job_id = '{job:D}' and not stale"))
            .ShouldBe(2);
        (await world.EvaluateLatestRevisionAsync(run)).ShouldBe("PASS");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Claim_ExpiredLeaseOfFinalizedJob_EndsFinishedNotLostWhenSideEffectingOrAtLeaseBudget(
        bool sideEffecting, bool atLeaseBudget)
    {
        var settings = atLeaseBudget
            ? new Dictionary<string, string?> { ["EVIDGATE:Jobs:Lease:MaxLeases"] = "1" }
            : null;
        await using var world = await StartAsync(settings);
        var (pool, holder, contender) = await TwoAgentsAsync(world);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, sideEffecting: sideEffecting, runId: run);
        var held = await world.ClaimNextAsync(holder, run, job);
        var finalized = await world.FinalizeHeldAsync(holder, run, job, lastSequence: 0, count: 0);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        (await world.SlotClosedByJobAsync(job)).ShouldBeTrue();
        await world.SetLeaseEndAsync(held.LeaseId, TimeSpan.FromSeconds(-5));

        var next = await world.ClaimAsync(contender);

        next.Status.ShouldBe(HttpStatusCode.OK, next.ErrorMessage);
        HeartbeatSteps.ClaimedJob(next).HasValue.ShouldBeFalse();
        (await world.JobAsync(job)).State.ShouldBe("finished", "a closed slot is finished before the lost rule applies");
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("expired");
        (await world.AuditAsync("job.lease_expire", job)).ShouldBe(1);
        (await world.AuditAsync("job.lose", job)).ShouldBe(0);
    }

    [Fact]
    public async Task Claim_ExpiryRacingFinalize_SkipsJobThenFinishesItAfterSlotCloses()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var (pool, holder, contender) = await TwoAgentsAsync(world);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 2);
        await world.SeedSlotAsync(run, shard);
        var held = await world.ClaimNextAsync(holder, run, job);
        await world.EndingEmitPassedAsync(holder, run, job, shard, held.Epoch, plan);
        var token = TestContext.Current.CancellationToken;

        // The slot row stays locked while the finalize holds the job's share lock and waits at the bind.
        await using var hold = await _fixture.OpenSuperuserAsync(world.Database);
        await using var tx = await hold.BeginTransactionAsync(token);
        await using (var lockSlot = new NpgsqlCommand(
            $"""
             select id from public.producer_slot
              where org_id = '{world.Org:D}' and run_id = '{run:D}' and producer_id = '{shard}'
                for update
             """,
            hold,
            tx))
        {
            (await lockSlot.ExecuteScalarAsync(token)).ShouldNotBeNull();
        }

        var finalize = world.FinalizeHeldAsync(holder, run, job, lastSequence: 2, count: 2);
        await world.WaitForLockWaitersAsync(1);
        await world.SetLeaseEndAsync(held.LeaseId, TimeSpan.FromSeconds(-5));

        var during = await world.ClaimAsync(contender);
        during.Status.ShouldBe(HttpStatusCode.OK, during.ErrorMessage);
        HeartbeatSteps.ClaimedJob(during).HasValue.ShouldBeFalse("a claim skips an expired job a finalize holds");
        (await world.JobAsync(job)).State.ShouldNotBe("queued");
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("active");
        (await world.SlotClosedByJobAsync(job)).ShouldBeFalse("the slot lock still holds the finalize");

        await tx.CommitAsync(token);
        var finalized = await finalize;
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        (await world.SlotClosedByJobAsync(job)).ShouldBeTrue();

        var next = await world.ClaimAsync(contender);
        next.Status.ShouldBe(HttpStatusCode.OK, next.ErrorMessage);
        HeartbeatSteps.ClaimedJob(next).HasValue.ShouldBeFalse();
        var after = await world.JobAsync(job);
        after.State.ShouldBe("finished");
        after.Epoch.ShouldBe(held.Epoch);
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("expired");
        (await world.AuditAsync("job.lease_expire", job)).ShouldBe(1);
        (await world.AuditAsync("job.lose", job)).ShouldBe(0);
    }

    private static async Task<(Guid Pool, LeaseAgent Holder, LeaseAgent Contender)> TwoAgentsAsync(JobLeaseWorld world)
    {
        var pool = await world.SeedPoolAsync();
        return (pool, await world.SeedAgentAsync(pool), await world.SeedAgentAsync(pool));
    }
}
