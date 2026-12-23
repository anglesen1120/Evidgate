using Evidgate.Modules.Orchestrator.Application.Runs;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class StuckRunSweepTests
{
    [Fact]
    public async Task Sweep_DueBoundary_IsStrictForTheDeadlineAndTheRetryAge()
    {
        var clock = AlignedClock();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(clock, database.Name);
        var runId = world.RunId;
        await world.SetRunStateAsync("collecting");
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await ExecuteInTransactionAsync(connection, transaction, "set local session_replication_role = replica");
        await ExecuteInTransactionAsync(
            connection,
            transaction,
            $"update public.run_state_event set occurred_at = now() - interval '30 minutes' where org_id = '{world.Org:D}' and run_id = '{runId:D}'");
        await ExecuteInTransactionAsync(connection, transaction, "set local session_replication_role = origin");

        await SetDeadlineAsync(connection, transaction, runId, "now() - interval '10 minutes'");
        (await CandidateActionsAsync(connection, transaction, runId)).ShouldBeEmpty();
        await SetDeadlineAsync(connection, transaction, runId, "now() - interval '10 minutes' + interval '1 second'");
        (await CandidateActionsAsync(connection, transaction, runId)).ShouldBeEmpty();
        await SetDeadlineAsync(connection, transaction, runId, "now() - interval '10 minutes' - interval '1 second'");
        (await CandidateActionsAsync(connection, transaction, runId)).ShouldBe(["reconcile_retry"]);

        await ExecuteInTransactionAsync(
            connection,
            transaction,
            "insert into public.run_repair (id, org_id, run_id, action, created_at) "
            + $"values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{runId:D}', 'reconcile_retry', now() - interval '10 minutes')");
        (await CandidateActionsAsync(connection, transaction, runId)).ShouldBeEmpty();
        await ExecuteInTransactionAsync(
            connection,
            transaction,
            $"update public.run_repair set created_at = now() - interval '10 minutes' - interval '1 second' where run_id = '{runId:D}'");
        (await CandidateActionsAsync(connection, transaction, runId)).ShouldBe(["stuck_alert"]);
        await transaction.CommitAsync(Token);
    }

    [Fact]
    public async Task Sweep_RunCanceledWhileWaitingOnTheRunLock_IsLeftAlone()
    {
        var clock = AlignedClock();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(clock, database.Name);
        var runId = world.RunId;
        await MarkStuckAsync(world, world.Org, runId);
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var transaction = await holder.BeginTransactionAsync(Token);
        await using (var lockRun = new NpgsqlCommand(
            $"select id from public.run where id = '{runId:D}' for no key update", holder, transaction))
        {
            await lockRun.ExecuteScalarAsync(Token);
        }

        var pending = Task.Run(() => Handler(world).HandleAsync(Payload(), null, Token).AsTask(), Token);
        await WaitForLockWaitersAsync(world, expected: 1);
        await ExecuteInTransactionAsync(
            holder,
            transaction,
            "set local session_replication_role = replica; "
            + $"update public.run set state = 'canceled' where org_id = '{world.Org:D}' and id = '{runId:D}'; "
            + "set local session_replication_role = origin");
        await transaction.CommitAsync(Token);
        await pending;

        (await RepairMarkersAsync(world, runId, StuckRunSweeps.ReconcileRetryAction)).ShouldBe(0);
        (await RepairMarkersAsync(world, runId, StuckRunSweeps.StuckAlertAction)).ShouldBe(0);
        (await RetryOutboxRowsAsync(world, runId)).ShouldBe(0);
        (await AlertAuditRowsAsync(world, runId)).ShouldBe(0);
    }

    [Fact]
    public async Task Sweep_StateChangeCommittedWhileWaitingOnTheRunLock_IsLeftAlone()
    {
        var clock = AlignedClock();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(clock, database.Name);
        var runId = world.RunId;
        await MarkStuckAsync(world, world.Org, runId);
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var transaction = await holder.BeginTransactionAsync(Token);
        await ExecuteInTransactionAsync(
            holder, transaction, $"select id from public.run where id = '{runId:D}' for no key update");

        var pending = Task.Run(() => Handler(world).HandleAsync(Payload(), null, Token).AsTask(), Token);
        await WaitForLockWaitersAsync(world, expected: 1);
        await ExecuteInTransactionAsync(
            holder,
            transaction,
            "set local session_replication_role = replica; "
            + "insert into public.run_state_event (id, org_id, run_id, seq, from_state, to_state) "
            + $"select '{Guid.CreateVersion7():D}', '{world.Org:D}', '{runId:D}', max(seq) + 1, 'collecting', 'collecting' "
            + $"from public.run_state_event where org_id = '{world.Org:D}' and run_id = '{runId:D}'; "
            + "set local session_replication_role = origin");
        await transaction.CommitAsync(Token);
        await pending;

        (await RepairMarkersAsync(world, runId, StuckRunSweeps.ReconcileRetryAction)).ShouldBe(0);
        (await RetryOutboxRowsAsync(world, runId)).ShouldBe(0);
    }

    [Fact]
    public async Task Sweep_OneRunThatCannotBeRepaired_DoesNotStopAnotherTenantsRepair()
    {
        var clock = AlignedClock();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(clock, database.Name);
        var failingRun = world.RunId;
        var (otherOrg, _) = await world.CreateOtherOrgAsync("other-org");
        var otherRun = (await world.SeedOtherRunAsync(otherOrg, 1)).RunId;
        await MarkStuckAsync(world, world.Org, failingRun);
        await MarkStuckAsync(world, otherOrg, otherRun);
        // The scan orders by deadline, so the failing run is offered first.
        await _fixture.ExecuteAsync(
            world.Database,
            $"update public.run set collection_deadline_at = now() - interval '1 hour' where id = '{failingRun:D}'");
        await _fixture.ExecuteAsync(
            world.Database,
            $$"""
            create function public.refuse_repair() returns trigger language plpgsql as $f$
              begin
                if new.run_id = '{{failingRun:D}}' then raise exception 'refused by the test'; end if;
                return new;
              end $f$;
            create trigger refuse_repair before insert on public.run_repair
              for each row execute function public.refuse_repair();
            """);

        await Handler(world).HandleAsync(Payload(), null, Token);

        (await RepairMarkersAsync(world, failingRun, StuckRunSweeps.ReconcileRetryAction)).ShouldBe(0);
        (await RetryOutboxRowsAsync(world, failingRun)).ShouldBe(0);
        (await RepairMarkersAsync(world, otherRun, StuckRunSweeps.ReconcileRetryAction)).ShouldBe(1);
        (await RetryOutboxRowsAsync(world, otherRun)).ShouldBe(1);
    }

    private static async Task ExecuteInTransactionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Token);
    }

    private static Task SetDeadlineAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid runId,
        string expression) =>
        ExecuteInTransactionAsync(
            connection,
            transaction,
            $"update public.run set collection_deadline_at = {expression} where id = '{runId:D}'");

    private static async Task<List<string>> CandidateActionsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid runId)
    {
        await using var command = new NpgsqlCommand(
            $"select action from evidgate.stuck_runs(interval '10 minutes', 200) where run_id = '{runId:D}' order by action",
            connection,
            transaction);
        await using var reader = await command.ExecuteReaderAsync(Token);
        var actions = new List<string>();
        while (await reader.ReadAsync(Token))
        {
            actions.Add(reader.GetString(0));
        }

        return actions;
    }
}
