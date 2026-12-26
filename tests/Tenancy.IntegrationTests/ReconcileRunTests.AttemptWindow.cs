// Which attempts a frozen revision holds, when the transaction that writes an attempt and the one that freezes overlap.
// Each order is driven here with two real transactions. The writer takes no run lock of its own, so what keeps the
// orders apart is the lock the database takes when it numbers the attempt.
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ReconcileRunTests
{
    [Fact]
    public async Task Attempt_Written_After_A_Freeze_By_An_Older_Transaction_Stays_Out_Of_The_Frozen_Revision()
    {
        await using var world = await StartAsync(attempts: false);
        var runId = world.RunId;
        var executionKey = world.Plan.Executions[0].ExecutionKey;

        // The ingest transaction begins first and reaches the run lock only after the freeze committed.
        await using var ingest = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
        await ingest.ExecuteAsync("select now()");
        await StartIncompleteRunAsync(world);
        (await FrozenKeysAsync(world, runId, 1)).ShouldBeEmpty();

        await WriteAttemptAsync(ingest, world, runId, executionKey);

        (await FrozenKeysAsync(world, runId, 1)).ShouldBeEmpty("revision 1 is frozen: a later write is not part of it");
    }

    [Fact]
    public async Task Attempt_Committed_Before_A_Freeze_By_A_Newer_Transaction_Is_In_The_Frozen_Revision()
    {
        await using var world = await StartAsync(attempts: false);
        var runId = world.RunId;
        var executionKey = world.Plan.Executions[0].ExecutionKey;
        await SetRunStateAsync(world, runId, "collecting");
        await CloseSlotAsync(world, runId, Producer, declaredLastSequence: 2, declaredCount: 2);
        await StoreEventsAsync(
            world,
            runId,
            new StoredEvent(Producer, 1, "test.step", null, ExecutionKey: executionKey));

        await using (var services = world.Api.Services.CreateAsyncScope())
        await using (var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
                         .BeginAsync(world.Org, null, false, Token))
        {
            // The freeze transaction begins first; the attempt commits before it takes the run lock.
            await services.ServiceProvider.GetRequiredService<ITenantDb>().ScalarAsync<DateTime>("select now()", null, Token);
            await using (var ingest = await TenantScope.BeginAsync(
                             _fixture.AppConnectionString(world.Database), world.Org))
            {
                await WriteAttemptAsync(ingest, world, runId, executionKey);
            }

            var outcome = await services.ServiceProvider.GetRequiredService<IRunReconciler>()
                .ReconcileAsync(runId, false, false, Token);
            await services.ServiceProvider.GetRequiredService<IReconcileFinisher>()
                .FinishAsync(runId, outcome.Comparison.ShouldNotBeNull(), Settlement(outcome), Token);
            await scope.CommitAsync(Token);
        }

        (await FrozenKeysAsync(world, runId, 1)).ShouldBe(
            [executionKey], "the freeze counted this attempt, so the revision it wrote holds it");
    }

    [Fact]
    public async Task A_Freeze_Waits_For_An_Attempt_Written_And_Not_Yet_Committed()
    {
        await using var world = await StartAsync(attempts: false);
        var runId = world.RunId;
        var executionKey = world.Plan.Executions[0].ExecutionKey;
        await SetRunStateAsync(world, runId, "collecting");
        await CloseSlotAsync(world, runId, Producer, declaredLastSequence: 2, declaredCount: 2);
        await StoreEventsAsync(
            world,
            runId,
            new StoredEvent(Producer, 1, "test.step", null, ExecutionKey: executionKey));

        await using var ingest = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
        await InsertAttemptAsync(ingest, world, runId, executionKey);
        var freeze = ReconcileAndFinishAsync(world, runId);
        await WaitForBlockedRunLockAsync(world, freeze);
        await ingest.CommitAsync();
        await freeze;

        (await FrozenKeysAsync(world, runId, 1)).ShouldBe(
            [executionKey], "the freeze waited for the writer, so revision 1 holds its attempt from the start");
    }

    private async Task WaitForBlockedRunLockAsync(IngestTestWorld world, Task freeze)
    {
        for (var poll = 0; poll < 200; poll++)
        {
            freeze.IsCompleted.ShouldBeFalse("the freeze ran past an uncommitted attempt instead of waiting for it");
            await using var probe = await TenantScope.BeginAsync(
                _fixture.AppConnectionString(world.Database), world.Org);
            var waiting = await probe.ScalarAsync<long>(
                "select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock'");
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), Token);
        }

        freeze.IsCompleted.ShouldBeTrue("no lock wait was seen in 10 seconds");
    }

    private static async Task WriteAttemptAsync(TenantScope ingest, IngestTestWorld world, Guid runId, string executionKey)
    {
        await InsertAttemptAsync(ingest, world, runId, executionKey);
        await ingest.CommitAsync();
    }

    private static async Task InsertAttemptAsync(TenantScope ingest, IngestTestWorld world, Guid runId, string executionKey) =>
        (await ingest.ExecuteAsync(
            """
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            select @id, pe.org_id, pe.run_id, pe.execution_key, tr.case_id, 1, 'passed', 'passed'
              from public.planned_execution pe
              join public.test_revision tr on tr.org_id = pe.org_id and tr.id = pe.case_revision_id
             where pe.org_id = @org_id and pe.run_id = @run_id and pe.execution_key = @execution_key
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", world.Org),
            ("run_id", runId),
            ("execution_key", executionKey))).ShouldBe(1);

    private static async Task<IReadOnlyList<string>> FrozenKeysAsync(IngestTestWorld world, Guid runId, int revisionNo)
    {
        await using var caller = await ContractScope.BeginAsync(world.Api, world.Org);
        var input = await caller.Resolve<IFrozenEvidence>().GetFrozenInputAsync(world.Org, runId, revisionNo, Token);

        return [.. input.ShouldNotBeNull().Attempts.Select(attempt => attempt.ExecutionKey)];
    }
}
