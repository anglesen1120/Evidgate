// The stuck-run sweep against a real PostgreSQL: a run that no transition moves past its deadline gets one reconcile
// retry, then one alert row, and nothing further. These cases drive the real schedule runner (with a fake clock for
// the ticks), the real task consumer, the real handler, the real outbox and the real audit writer, so what they prove
// is the platform path and not a handler body called by hand.
//
// The clock split matters: the sweep's scan compares `collection_deadline_at` and `run_state_event.occurred_at` with
// the database's `now()` (inside `evidgate.stuck_runs`), exactly like the reconcile attempt it triggers. The
// FakeTimeProvider only moves the schedule's ticks, so a case that wants the database to see stale timestamps writes
// them into the past (`OldDeadlineAsync`, `BackdateStateEventsAsync`, `BackdateRepairsAsync`).
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed partial class StuckRunSweepTests
{
    private readonly PostgresTenancyFixture _fixture;

    public StuckRunSweepTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ------------------------------------------------------------------ three ticks over one stuck run

    [Fact]
    public async Task Sweep_ThreeTicksOverOneStuckRun_OneRetryThenOneAlertThenNothing()
    {
        var clock = AlignedClock();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(clock, database.Name);
        var runId = world.RunId;

        await MarkStuckAsync(world, world.Org, runId);

        await TickAsync(world, clock);

        (await RepairMarkersAsync(world, runId, StuckRunSweeps.ReconcileRetryAction))
            .ShouldBe(1, "the first tick records the one retry marker");
        (await RepairMarkersAsync(world, runId, StuckRunSweeps.StuckAlertAction)).ShouldBe(0);
        (await RetryOutboxRowsAsync(world, runId))
            .ShouldBe(1, "the retry marker and its one reconcile outbox row are one transaction");
        (await RetryOutboxOrgAsync(world, runId))
            .ShouldBe(world.Org, "the outbox row lands in the run's own tenant");
        (await world.ScalarAsync<string>(
                $"select task_type || '|' || (payload ->> 'run_id') from public.outbox where idempotency_key = '{StuckRunSweeps.RetryIdempotencyKey(runId)}'"))
            .ShouldBe($"{RunReconcileContract.OutboxTaskType}|{runId:D}");
        (await AlertAuditRowsAsync(world, runId)).ShouldBe(0, "a retry is not yet an alert");

        await AgeEverythingAsync(world, world.Org, runId);

        await TickAsync(world, clock);

        (await RepairMarkersAsync(world, runId, StuckRunSweeps.ReconcileRetryAction)).ShouldBe(1);
        (await RepairMarkersAsync(world, runId, StuckRunSweeps.StuckAlertAction))
            .ShouldBe(1, "a full interval after the retry, the run is due its one alert");
        (await RetryOutboxRowsAsync(world, runId)).ShouldBe(1, "the alert queues no second retry");
        (await AlertAuditRowsAsync(world, runId)).ShouldBe(1, "the alert is one audit row on the run");

        var row = await world.ScalarAsync<string>(
            "select actor_type || '|' || actor_id || '|' || coalesce(metadata ->> 'reason', '') || '|' || coalesce(project_id::text, '') "
            + $"from public.audit_log where org_id = '{world.Org:D}' "
            + $"and action = '{StuckRunSweeps.DriftDetectedAction}' and object_type = 'run' and object_id = '{runId:D}'");
        row.ShouldBe($"system|system|{StuckRunSweeps.StuckRunReason}|{world.Project:D}");

        await AgeEverythingAsync(world, world.Org, runId);

        await TickAsync(world, clock);

        (await RepairMarkersAsync(world, runId, StuckRunSweeps.ReconcileRetryAction)).ShouldBe(1);
        (await RepairMarkersAsync(world, runId, StuckRunSweeps.StuckAlertAction)).ShouldBe(1, "an alerted run is not offered again");
        (await RetryOutboxRowsAsync(world, runId)).ShouldBe(1);
        (await AlertAuditRowsAsync(world, runId)).ShouldBe(1, "the third tick adds no audit row");
    }

    // ------------------------------------------------------------------ the retry is a reconcile the reconciler accepts

    [Fact]
    public async Task Sweep_Retry_IsAcceptedByTheReconciler_AndDecidesTheRun()
    {
        var clock = AlignedClock();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(clock, database.Name);
        var runId = world.RunId;

        await MarkStuckAsync(world, world.Org, runId);

        await Handler(world).HandleAsync(Payload(), null, Token);

        (await RetryOutboxRowsAsync(world, runId)).ShouldBe(1, "the retry is one outbox row");

        await DispatchAndReconcileAsync(world, runId);

        (await world.ScalarAsync<string>($"select state from public.run where id = '{runId:D}'"))
            .ShouldBe("incomplete", "the overdue run's open shard is decided by the retry the sweep queued");
        (await world.ScalarAsync<long>(
                $"select count(*) from public.evidence_revision where org_id = '{world.Org:D}' and run_id = '{runId:D}'"))
            .ShouldBe(1, "the accepted attempt froze one revision");

        await TickAsync(world, clock);

        (await RepairMarkersAsync(world, runId, StuckRunSweeps.StuckAlertAction))
            .ShouldBe(0, "a run the retry decided is terminal and never alerted on");
        (await RetryOutboxRowsAsync(world, runId)).ShouldBe(1);
        (await AlertAuditRowsAsync(world, runId)).ShouldBe(0);
    }

    // ------------------------------------------------------------------ boundaries and exclusions

    [Fact]
    public async Task Sweep_DeadlineWithinOneInterval_DoesNothing()
    {
        var clock = AlignedClock();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(clock, database.Name);
        var runId = world.RunId;

        await world.SetRunStateAsync("collecting");

        // The deadline has passed, but by a few seconds less than one interval: the run has not sat stuck long enough.
        await _fixture.ExecuteAsync(
            world.Database,
            $"update public.run set collection_deadline_at = now() - interval '10 minutes' + interval '15 seconds' where id = '{runId:D}'");
        await BackdateStateEventsAsync(world, world.Org, runId);

        await TickAsync(world, clock);

        (await RepairMarkersAsync(world, runId, StuckRunSweeps.ReconcileRetryAction)).ShouldBe(0);
        (await RetryOutboxRowsAsync(world, runId)).ShouldBe(0);
        (await AlertAuditRowsAsync(world, runId)).ShouldBe(0);
    }

    [Fact]
    public async Task Sweep_RecentStateEvent_SuppressesTheRepair()
    {
        var clock = AlignedClock();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(clock, database.Name);
        var runId = world.RunId;

        await OldDeadlineAsync(world, runId);

        // The transition to collecting writes a state event at the database's now(), so the run did move recently even
        // though its deadline is old: the sweep leaves it be.
        await world.SetRunStateAsync("collecting");

        await TickAsync(world, clock);

        (await RepairMarkersAsync(world, runId, StuckRunSweeps.ReconcileRetryAction)).ShouldBe(0);
        (await RetryOutboxRowsAsync(world, runId)).ShouldBe(0);
        (await AlertAuditRowsAsync(world, runId)).ShouldBe(0);
    }

    [Fact]
    public async Task Sweep_TerminalRuns_AreNeverTouched()
    {
        var clock = AlignedClock();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(clock, database.Name);

        // One fresh run per terminal state, each old enough for the scan to consider it if its state allowed.
        foreach (var terminal in new[] { "canceled", "complete", "incomplete" })
        {
            var run = await world.SeedOtherRunAsync(world.Org, 1);
            await RunStateWalk.MoveAsync(_fixture, world.Database, run.RunId, terminal);
            await OldDeadlineAsync(world, run.RunId);
            await BackdateStateEventsAsync(world, world.Org, run.RunId);
        }

        await TickAsync(world, clock);

        (await world.CountAsync("run_repair")).ShouldBe(0, "a canceled, complete or incomplete run is never repaired");
        (await AnyStuckOutboxRowsAsync(world)).ShouldBe(0, "no retry is queued for a terminal run");
        (await world.ScalarAsync<long>(
                $"select count(*) from public.audit_log where action = '{StuckRunSweeps.DriftDetectedAction}'"))
            .ShouldBe(0, "no alert is written for a terminal run");
    }

    // ------------------------------------------------------------------ one tenant per repair

    [Fact]
    public async Task Sweep_TwoOrgs_EachRunIsRepairedInItsOwnTenant()
    {
        var clock = AlignedClock();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(clock, database.Name);
        var firstRun = world.RunId;

        var (otherOrg, _) = await world.CreateOtherOrgAsync("other-org");
        var second = await world.SeedOtherRunAsync(otherOrg, 1);
        var secondRun = second.RunId;

        await MarkStuckAsync(world, world.Org, firstRun);
        await MarkStuckAsync(world, otherOrg, secondRun);

        await TickAsync(world, clock);

        (await RetryOutboxOrgAsync(world, firstRun)).ShouldBe(world.Org, "the first tenant's retry stays in the first tenant");
        (await RetryOutboxOrgAsync(world, secondRun)).ShouldBe(otherOrg, "the second tenant's retry stays in the second tenant");
        (await RepairMarkersAsync(world, firstRun, StuckRunSweeps.ReconcileRetryAction)).ShouldBe(1);
        (await RepairMarkersAsync(world, secondRun, StuckRunSweeps.ReconcileRetryAction)).ShouldBe(1);
        (await world.ScalarAsync<long>(
                $"select count(*) from public.run_repair where org_id = '{world.Org:D}' and run_id = '{secondRun:D}'"))
            .ShouldBe(0, "a repair never lands in another tenant");

        await AgeEverythingAsync(world, world.Org, firstRun);
        await AgeEverythingAsync(world, otherOrg, secondRun);

        await TickAsync(world, clock);

        (await AlertAuditRowsForOrgAsync(world, world.Org, firstRun)).ShouldBe(1);
        (await AlertAuditRowsForOrgAsync(world, otherOrg, secondRun)).ShouldBe(1);
        (await AlertAuditRowsForOrgAsync(world, otherOrg, firstRun))
            .ShouldBe(0, "the first tenant's alert row is not in the second tenant's chain");
        (await AlertAuditRowsForOrgAsync(world, world.Org, secondRun))
            .ShouldBe(0, "the second tenant's alert row is not in the first tenant's chain");
        (await world.ScalarAsync<long>(
                $"select count(*) from public.run_repair where org_id = '{otherOrg:D}' and run_id = '{firstRun:D}'"))
            .ShouldBe(0);
        (await RepairMarkersAsync(world, firstRun, StuckRunSweeps.StuckAlertAction)).ShouldBe(1);
        (await RepairMarkersAsync(world, secondRun, StuckRunSweeps.StuckAlertAction)).ShouldBe(1);
    }

    // ------------------------------------------------------------------ two workers racing one candidate list

    [Fact]
    public async Task Sweep_TwoWorkersRacingTheSameCandidates_ProduceOneRetryAndOneAlert()
    {
        var clock = AlignedClock();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(clock, database.Name);
        var runId = world.RunId;

        await MarkStuckAsync(world, world.Org, runId);

        Task Invoke() => Task.Run(() => Handler(world).HandleAsync(Payload(), null, Token).AsTask(), Token);

        // Both workers read the same candidate list and queue on the run row's lock; the first commits its marker and
        // outbox row, the second's marker insert hits the unique (org_id, run_id, action) key and does nothing.
        await RaceAsync(world, runId, Invoke, Invoke);

        (await RetryOutboxRowsAsync(world, runId)).ShouldBe(1, "two racing workers queue one retry");
        (await RepairMarkersAsync(world, runId, StuckRunSweeps.ReconcileRetryAction)).ShouldBe(1, "one retry marker");
        (await RepairMarkersAsync(world, runId, StuckRunSweeps.StuckAlertAction)).ShouldBe(0);
        (await AlertAuditRowsAsync(world, runId)).ShouldBe(0);

        await AgeEverythingAsync(world, world.Org, runId);

        // Same race on the alert step: the alert has no outbox dedupe behind it, so only the marker's unique key
        // keeps two racing workers from writing two audit rows.
        await RaceAsync(world, runId, Invoke, Invoke);

        (await RepairMarkersAsync(world, runId, StuckRunSweeps.StuckAlertAction)).ShouldBe(1, "one alert marker");
        (await AlertAuditRowsAsync(world, runId)).ShouldBe(1, "two racing workers write one alert audit row");
        (await RetryOutboxRowsAsync(world, runId)).ShouldBe(1, "the alert race queues no second retry");
    }

    /// <summary>Pushes the deadline, state events and repair markers a full interval into the past, for the next tick.</summary>
    private async Task AgeEverythingAsync(IngestTestWorld world, Guid orgId, Guid runId)
    {
        await OldDeadlineAsync(world, runId);
        await BackdateStateEventsAsync(world, orgId, runId);
        await BackdateRepairsAsync(world, runId);
    }
}
