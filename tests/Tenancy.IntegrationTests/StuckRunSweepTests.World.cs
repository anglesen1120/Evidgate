using System.Diagnostics;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class StuckRunSweepTests
{
    // ------------------------------------------------------------------ world and driving

    /// <summary>
    /// One migrated database with an org, a project, a run and a producer slot, composed with the production queue
    /// mechanism and a <see cref="FakeTimeProvider"/> so a case drives the schedule instead of waiting for it. The
    /// database is private per case: the scan names every stuck run in the database, so sharing one would let a case
    /// act on another case's runs.
    /// </summary>
    private async Task<IngestTestWorld> StartAsync(FakeTimeProvider clock, string database)
    {
        var holder = new DatabaseNameHolder();

        var world = await IngestTestWorld.StartAsync(
            _fixture,
            IngestTestWorld.Writer(),
            services: services =>
            {
                services.AddEvidgateTasks(new ConfigurationBuilder().Build());
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);

                // Grants and row level security are evaluated against the switched role, so the scan really runs
                // with the sweep role's privileges; the database name is only known once the world has started.
                services.RemoveAll<IWorkerSchedDataSource>();
                services.AddSingleton<IWorkerSchedDataSource>(_ => new SweepRoleDataSource(_fixture, holder));
            },
            database: database);

        holder.Name = world.Database;
        return world;
    }

    /// <summary>The database name, filled in once the world exists and read when the sweep first opens a connection.</summary>
    private sealed class DatabaseNameHolder
    {
        public string Name { get; set; } = string.Empty;
    }

    /// <summary>Opens the sweep role's connection: a superuser connection switched with <c>set role</c>.</summary>
    private sealed class SweepRoleDataSource(PostgresTenancyFixture fixture, DatabaseNameHolder database)
        : IWorkerSchedDataSource
    {
        public async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken = default)
        {
            var connection = await fixture.OpenSuperuserAsync(database.Name).ConfigureAwait(false);
            try
            {
                await using var switchRole = connection.CreateCommand();
                switchRole.CommandText = "set role evidgate_worker_sched";
                await switchRole.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            return connection;
        }
    }

    /// <summary>
    /// A fixed, cron-aligned instant: the runner composes the occurrences due in its lookback window from the
    /// schedules' crons, so a boundary-aligned start puts every fire on an exact ten-minute mark.
    /// </summary>
    private static FakeTimeProvider AlignedClock() =>
        new(new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero));

    private static StuckRunSweepPayload Payload() => new(StuckRunSweeps.BatchSize);

    /// <summary>Runs one schedule pass at the fake instant (which only ENQUEUES the schedule's task rows).</summary>
    private static Task<int> FireAsync(IngestTestWorld world, FakeTimeProvider clock) =>
        world.Host.Services.GetRequiredService<TaskScheduleRunner>().RunOnceAsync(clock.GetUtcNow(), Token);

    /// <summary>
    /// One tick: a schedule pass and the maintenance consumer running the stuck-run sweep's fire to done. The
    /// collection-deadline sweep fires on the same cadence, so the wait counts our own task type's completions only.
    /// </summary>
    private static async Task TickAsync(IngestTestWorld world, FakeTimeProvider clock)
    {
        var completed = await CountDoneAsync(world, StuckRunSweeps.ScheduleName);

        (await FireAsync(world, clock)).ShouldBeGreaterThan(
            0,
            customMessage: "the schedule pass fires the registered sweeps");

        var consumer = world.Host.Services.GetRequiredService<TaskConsumer>();
        for (var attempt = 0; attempt < 30; attempt++)
        {
            if (await CountDoneAsync(world, StuckRunSweeps.ScheduleName) > completed)
            {
                // The next tick lands one interval later: the fire key is (schedule_name, fire_at), so a tick at
                // the same fake instant would insert no new task row.
                clock.Advance(StuckRunSweeps.Interval);
                return;
            }

            await consumer.PollOnceAsync(MaintenanceQueue, Token);
        }

        (await CountDoneAsync(world, StuckRunSweeps.ScheduleName)).ShouldBeGreaterThan(
            completed,
            customMessage: "the maintenance consumer runs this tick's stuck-run sweep to done");
        clock.Advance(StuckRunSweeps.Interval);
    }

    /// <summary>Runs the sweep's handler directly, the way a claimed task row invokes it.</summary>
    private static StuckRunSweepTaskHandler Handler(IngestTestWorld world) =>
        world.Host.Services.GetRequiredService<StuckRunSweepTaskHandler>();

    private static Task<long> CountDoneAsync(IngestTestWorld world, string taskType) =>
        world.CountAsync("task", where: $"task_type = '{taskType}' and state = 'done'");

    private const string MaintenanceQueue = "maintenance";

    private const string DefaultQueue = "default";

    /// <summary>Moves a run to <c>collecting</c> and pushes its deadline and state events a full interval past the scan's threshold.</summary>
    private async Task MarkStuckAsync(IngestTestWorld world, Guid orgId, Guid runId)
    {
        await RunStateWalk.MoveAsync(_fixture, world.Database, runId, "collecting");
        await OldDeadlineAsync(world, runId);
        await BackdateStateEventsAsync(world, orgId, runId);
    }

    /// <summary>Moves the deadline well past one interval so the database's own comparison names the run stuck.</summary>
    private Task OldDeadlineAsync(IngestTestWorld world, Guid runId) =>
        _fixture.ExecuteAsync(
            world.Database,
            $"update public.run set collection_deadline_at = now() - interval '11 minutes' where id = '{runId:D}'");

    /// <summary>
    /// The events are append-only for every role (0082's guard), so the owner skips the trigger for this backdate,
    /// the way the other suites move an append-only timestamp into the past.
    /// </summary>
    private async Task BackdateStateEventsAsync(IngestTestWorld world, Guid orgId, Guid runId)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await using (var mode = new NpgsqlCommand("set local session_replication_role = replica", connection, transaction))
        {
            await mode.ExecuteNonQueryAsync(Token);
        }

        await using (var update = new NpgsqlCommand(
            $"update public.run_state_event set occurred_at = now() - interval '11 minutes' where org_id = '{orgId:D}' and run_id = '{runId:D}'",
            connection,
            transaction))
        {
            (await update.ExecuteNonQueryAsync(Token)).ShouldBeGreaterThanOrEqualTo(
                1,
                "the run carries at least the state event its transition wrote");
        }

        await transaction.CommitAsync(Token);
    }

    /// <summary>
    /// Pushes a repair marker a full interval into the past, so the next tick is offered the next repair step of the
    /// same run: the retry's age is what turns a retry into an alert candidate.
    /// </summary>
    private Task BackdateRepairsAsync(IngestTestWorld world, Guid runId) =>
        _fixture.ExecuteAsync(
            world.Database,
            $"update public.run_repair set created_at = now() - interval '11 minutes' where run_id = '{runId:D}'");

    private static Task<long> RepairMarkersAsync(IngestTestWorld world, Guid runId, string action) =>
        world.ScalarAsync<long>(
            $"select count(*) from public.run_repair where run_id = '{runId:D}' and action = '{action}'");

    private static Task<long> RetryOutboxRowsAsync(IngestTestWorld world, Guid runId) =>
        world.ScalarAsync<long>(
            $"select count(*) from public.outbox where idempotency_key = '{StuckRunSweeps.RetryIdempotencyKey(runId)}'");

    private static Task<Guid?> RetryOutboxOrgAsync(IngestTestWorld world, Guid runId) =>
        world.ScalarAsync<Guid?>(
            $"select org_id from public.outbox where idempotency_key = '{StuckRunSweeps.RetryIdempotencyKey(runId)}'");

    private static Task<long> AlertAuditRowsAsync(IngestTestWorld world, Guid runId) =>
        world.ScalarAsync<long>(
            "select count(*) from public.audit_log "
            + $"where action = '{StuckRunSweeps.DriftDetectedAction}' and object_type = 'run' and object_id = '{runId:D}'");

    private static Task<long> AlertAuditRowsForOrgAsync(IngestTestWorld world, Guid orgId, Guid runId) =>
        world.ScalarAsync<long>(
            "select count(*) from public.audit_log "
            + $"where org_id = '{orgId:D}' and action = '{StuckRunSweeps.DriftDetectedAction}' "
            + $"and object_type = 'run' and object_id = '{runId:D}'");

    private static Task<long> AnyStuckOutboxRowsAsync(IngestTestWorld world) =>
        world.CountAsync("outbox", where: "idempotency_key like 'orchestrator:run:%:reconcile:stuck'");

    /// <summary>Dispatches the outbox and runs the reconcile consumer until the run leaves <c>collecting</c>.</summary>
    private static async Task DispatchAndReconcileAsync(IngestTestWorld world, Guid runId)
    {
        await world.Host.Services.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(Token);

        var consumer = world.Host.Services.GetRequiredService<TaskConsumer>();
        for (var attempt = 0; attempt < 30; attempt++)
        {
            var state = await world.ScalarAsync<string>($"select state from public.run where id = '{runId:D}'");
            if (!string.Equals(state, "collecting", StringComparison.Ordinal))
            {
                return;
            }

            await consumer.PollOnceAsync(DefaultQueue, Token);
        }

        (await world.ScalarAsync<string>($"select state from public.run where id = '{runId:D}'")).ShouldNotBe(
            "collecting",
            "the queued reconcile accepted the retry and decided the run");
    }

    /// <summary>
    /// Holds the run row <c>FOR NO KEY UPDATE</c> on a third connection until both racing sweeps are waiting on it,
    /// then releases it: the barrier is the database's own lock, not a timer.
    /// </summary>
    private async Task RaceAsync(IngestTestWorld world, Guid runId, Func<Task> first, Func<Task> second)
    {
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var transaction = await holder.BeginTransactionAsync(Token);
        await using (var lockRun = new NpgsqlCommand(
            $"select id from public.run where id = '{runId:D}' for no key update", holder, transaction))
        {
            await lockRun.ExecuteScalarAsync(Token);
        }

        var firstTask = Task.Run(first);
        var secondTask = Task.Run(second);
        await WaitForLockWaitersAsync(world, expected: 2);

        await transaction.RollbackAsync(Token);
        await Task.WhenAll(firstTask, secondTask);
    }

    /// <summary>Waits until <paramref name="expected"/> sessions are blocked on the run row's lock.</summary>
    private async Task WaitForLockWaitersAsync(IngestTestWorld world, int expected)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(20))
        {
            await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
            await using var command = new NpgsqlCommand(
                """
                select count(*)
                  from pg_stat_activity
                 where wait_event_type = 'Lock'
                   and query ilike '%for no key update of r%'
                   and pid <> pg_backend_pid()
                """,
                connection);
            var waiting = (long)(await command.ExecuteScalarAsync(Token))!;
            if (waiting >= expected)
            {
                return;
            }

            await Task.Delay(20, Token);
        }

        throw new TimeoutException($"expected {expected} sweeps waiting on the run row lock");
    }
}
