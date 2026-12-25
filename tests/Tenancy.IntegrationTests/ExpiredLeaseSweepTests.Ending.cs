using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The sweep on a job whose producer slot is already closed: it ends finished, not queued and not lost; and the
/// two deterministic orders of expiry against a finalize show a closed slot never sits beside a queued job.
/// </summary>
public sealed partial class ExpiredLeaseSweepTests
{
    [Fact]
    public async Task Sweep_ExpiredLeaseOfFinalizedJob_EndsFinishedAndReconcilesAfter()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 2);
        await world.SeedSlotAsync(run, shard);
        await world.PinPlannedCasesPolicyAsync(run);
        var held = await world.ClaimNextAsync(agent, run, job);
        await world.EndingEmitPassedAsync(agent, run, job, shard, held.Epoch, plan);
        var finalized = await world.FinalizeHeldAsync(agent, run, job, lastSequence: 2, count: 2);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        (await world.SlotClosedByJobAsync(job)).ShouldBeTrue();
        await world.SetLeaseEndAsync(held.LeaseId, TimeSpan.FromSeconds(-5));

        await world.SweepAsync();

        var after = await world.JobAsync(job);
        after.State.ShouldBe("finished");
        after.Epoch.ShouldBe(held.Epoch);
        (await world.FinishReasonAsync(job)).ShouldBe(string.Empty);
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("expired");
        (await world.AuditCountAsync("job.lease_expire", job)).ShouldBe(1);
        (await world.CountAsync(
            $"""
             select count(*) from public.audit_log
              where org_id = '{world.Org:D}' and action = 'job.lease_expire' and object_id = '{job:D}'
                and metadata->>'state' = 'finished' and metadata->>'source' = 'sweep'
                and metadata->>'holder_id' = '{agent.IdentityId:D}'
             """)).ShouldBe(1);
        (await world.AuditCountAsync("job.lose", job)).ShouldBe(0);

        await world.CollectAsync(run);
        var outcome = await world.ReconcileAsync(run);

        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared);
        (await world.RevisionSummaryAsync(run)).ShouldBe("complete|{}");
        (await world.RunStateAsync(run)).ShouldBe("complete");
        (await world.EvaluateLatestRevisionAsync(run)).ShouldBe("PASS");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Sweep_ExpiredLeaseOfFinalizedJob_EndsFinishedNotLostWhenSideEffectingOrAtLeaseBudget(
        bool sideEffecting, bool atLeaseBudget)
    {
        // The meter is process-wide, so only the presence of the label is asserted.
        var states = new ConcurrentBag<string?>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == EvidgateTelemetry.MeterName
                && instrument.Name == EvidgateTelemetry.JobLeasesExpiredMetricName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "state")
                {
                    states.Add(tag.Value as string);
                }
            }
        });
        listener.Start();

        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        var settings = atLeaseBudget
            ? new Dictionary<string, string?> { ["EVIDGATE:Jobs:Lease:MaxLeases"] = "1" }
            : null;
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, settings, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, sideEffecting: sideEffecting, runId: run);
        var held = await world.ClaimNextAsync(agent, run, job);
        var finalized = await world.FinalizeHeldAsync(agent, run, job, lastSequence: 0, count: 0);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        (await world.SlotClosedByJobAsync(job)).ShouldBeTrue();
        await world.SetLeaseEndAsync(held.LeaseId, TimeSpan.FromSeconds(-5));

        await world.SweepAsync();

        (await world.JobAsync(job)).State.ShouldBe("finished", "a closed slot is finished before the lost rule applies");
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("expired");
        (await world.AuditCountAsync("job.lease_expire", job)).ShouldBe(1);
        (await world.AuditCountAsync("job.lose", job)).ShouldBe(0);
        states.ShouldContain("finished", "the expiry counter names the state the job was left in");
    }

    [Fact]
    public async Task Sweep_WaitsForFinalizeHoldingJob_ThenFinishesJobWhoseSlotClosed()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 2);
        await world.SeedSlotAsync(run, shard);
        var held = await world.ClaimNextAsync(agent, run, job);
        await world.EndingEmitPassedAsync(agent, run, job, shard, held.Epoch, plan);

        // The slot row stays locked while the finalize takes the job's share lock and waits, as a finalize in flight does.
        await using var hold = await _fixture.OpenSuperuserAsync(world.Database);
        await using var tx = await hold.BeginTransactionAsync(Token);
        await using (var lockSlot = new NpgsqlCommand(
            $"""
             select id from public.producer_slot
              where org_id = '{world.Org:D}' and run_id = '{run:D}' and producer_id = '{shard}'
                for update
             """,
            hold,
            tx))
        {
            (await lockSlot.ExecuteScalarAsync(Token)).ShouldNotBeNull();
        }

        var finalize = world.FinalizeHeldAsync(agent, run, job, lastSequence: 2, count: 2);
        await world.WaitForLockWaitersAsync(1);
        await world.SetLeaseEndAsync(held.LeaseId, TimeSpan.FromSeconds(-5));
        var sweep = world.OrgSweepHandler().SweepOrganizationAsync(world.Org, Token);
        await world.WaitForLockWaitersAsync(2);

        await tx.CommitAsync(Token);
        var finalized = await finalize;
        await sweep;

        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        (await world.SlotClosedByJobAsync(job)).ShouldBeTrue();
        var after = await world.JobAsync(job);
        after.State.ShouldBe("finished", "the slot closed while the sweep waited for the job lock");
        after.Epoch.ShouldBe(held.Epoch);
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("expired");
        (await world.AuditCountAsync("job.lease_expire", job)).ShouldBe(1);
        (await world.AuditCountAsync("job.lose", job)).ShouldBe(0);
    }

    [Fact]
    public async Task Sweep_First_NamedExpiredLeaseRequeues_ThenFinalizeWaitingAnswers409StaleLeaseWithSlotOpen()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 2);
        await world.SeedSlotAsync(run, shard);
        var held = await world.ClaimNextAsync(agent, run, job);
        await world.EndingEmitPassedAsync(agent, run, job, shard, held.Epoch, plan);
        await world.SetLeaseEndAsync(held.LeaseId, TimeSpan.FromSeconds(-5));

        // The job row stays locked while both the sweep's expiry and the finalize queue behind it, expiry first.
        await using var hold = await _fixture.OpenSuperuserAsync(world.Database);
        await using var tx = await hold.BeginTransactionAsync(Token);
        await using (var lockJob = new NpgsqlCommand(
            $"select id from public.job where org_id = '{world.Org:D}' and id = '{job:D}' for update",
            hold,
            tx))
        {
            (await lockJob.ExecuteScalarAsync(Token)).ShouldNotBeNull();
        }

        var sweep = world.OrgSweepHandler().SweepOrganizationAsync(world.Org, Token);
        await world.WaitForLockWaitersAsync(1);
        var finalize = world.FinalizeHeldAsync(agent, run, job, lastSequence: 2, count: 2);
        await world.WaitForLockWaitersAsync(2);

        await tx.CommitAsync(Token);
        await sweep;
        var finalized = await finalize;

        var after = await world.JobAsync(job);
        after.State.ShouldBe("queued", "the open slot's lease expired first and requeued the job");
        after.Epoch.ShouldBe(held.Epoch);
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("expired");
        finalized.Status.ShouldBe(HttpStatusCode.Conflict, finalized.ErrorMessage);
        finalized.ErrorCode.ShouldBe("stale_lease");
        var slotClosed = await world.SlotClosedByJobAsync(job);
        slotClosed.ShouldBeFalse("the refused finalize closed nothing");
        (slotClosed && after.State == "queued").ShouldBeFalse("a closed slot never sits beside a queued job");
    }

}
