using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Healing.Contracts;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The run path's ledger edges: the call id is the generation id, the row's cost comes only from the ledger, an open
/// call record defers and is reconciled later, a changed target kind is refused before any send, and cancel wins once.
/// </summary>
public sealed partial class AuthoringChecklistGenerationTests
{
    [Fact]
    public async Task Run_GatewayThrowsAfterSend_EndsFailedWithLedgerCallIdAndCost()
    {
        await using var world = await SeedWorldAsync(spy =>
        {
            spy.Throw = new InvalidOperationException("provider transport failed");
            spy.CostMicro = 700;
        });
        try
        {
            var started = await StartAsync(world);
            var generationId = started.Value!.GenerationId;

            await RunAsync(world, generationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            world.Spy.RequestedCallIds.ShouldBe([generationId]);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and outcome_code = 'error' and error ->> 'code' = 'llm_call_failed' and ai_run_id = '{generationId:D}' and cost_micro = 700")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.generation.create' and metadata ->> 'cost_micro' = '700' and metadata ->> 'run_id' = '{generationId:D}'")).ShouldBe(1);

            await RunAsync(world, generationId);
            world.Spy.InvokeCalls.ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_PendingCallRecord_EndsFailedWithoutCostAndDefersWithinLease()
    {
        await using var world = await SeedWorldAsync(spy => spy.Pending = true);
        try
        {
            var started = await StartAsync(world);
            var generationId = started.Value!.GenerationId;
            world.Spy.Throw = new InvalidOperationException("connection reset while waiting for the answer");

            await Should.ThrowAsync<TaskDeferredException>(() => RunAsync(world, generationId));

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and error ->> 'code' = 'llm_call_failed' and ai_run_id = '{generationId:D}' and cost_micro is null")).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.generation.create' and metadata ->> 'cost_micro' is null and metadata ->> 'run_id' = '{generationId:D}'")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);

            world.Spy.Throw = null;
            world.Spy.Pending = false;
            world.Spy.CostMicro = 900;
            await Should.ThrowAsync<TaskDeferredException>(() => RunAsync(world, generationId));

            world.Spy.InvokeCalls.ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and cost_micro is null")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_PendingCallRecord_StartedBeforeLeaseWindow_ReconcilesOnLaterPass()
    {
        await using var world = await SeedWorldAsync(spy => spy.Pending = true);
        try
        {
            var started = await StartAsync(world);
            var generationId = started.Value!.GenerationId;
            world.Spy.OnInvoke = _ => Fixture.ExecuteAsync(
                world.Database,
                $"update public.authoring_generation set started_at = now() - interval '11 minutes' where id = '{generationId:D}'");
            world.Spy.Throw = new InvalidOperationException("connection reset while waiting for the answer");

            await Should.ThrowAsync<TaskDeferredException>(() => RunAsync(world, generationId));
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and ai_run_id = '{generationId:D}' and cost_micro is null")).ShouldBe(1);

            world.Spy.OnInvoke = null;
            world.Spy.Throw = null;
            world.Spy.Pending = false;
            world.Spy.CostMicro = 900;
            await RunAsync(world, generationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and cost_micro = 900 and ai_run_id = '{generationId:D}'")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_StaleRunningRow_EndsFailedWithLedgerCallIdAndCost()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            var generationId = started.Value!.GenerationId;
            await SeedCallRowAsync(world, generationId);
            world.Spy.FindResult = new AuthoringLlmCallRecord(false, true, 640);
            await MarkRunningStaleAsync(world, generationId);

            await RunAsync(world, generationId);

            world.Spy.InvokeCalls.ShouldBe(0);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and outcome_code = 'error' and error ->> 'code' = 'generation_interrupted' and ai_run_id = '{generationId:D}' and cost_micro = 640")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);

            await RunAsync(world, generationId);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_StaleRunningRowWithPendingRecord_EndsFailedNullCostThenReconciles()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            var generationId = started.Value!.GenerationId;
            await SeedCallRowAsync(world, generationId);
            world.Spy.FindResult = new AuthoringLlmCallRecord(true, true, 640);
            await MarkRunningStaleAsync(world, generationId);

            await Should.ThrowAsync<TaskDeferredException>(() => RunAsync(world, generationId));

            world.Spy.InvokeCalls.ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and error ->> 'code' = 'generation_interrupted' and ai_run_id = '{generationId:D}' and cost_micro is null")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);

            world.Spy.FindResult = new AuthoringLlmCallRecord(false, true, 640);
            await RunAsync(world, generationId);

            world.Spy.InvokeCalls.ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and cost_micro = 640 and ai_run_id = '{generationId:D}'")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_CanceledRunningRowWhoseJobDied_ReconcilesLateCostOnce()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            var generationId = started.Value!.GenerationId;
            await SeedCallRowAsync(world, generationId);
            world.Spy.FindResult = new AuthoringLlmCallRecord(false, true, 520);
            await Fixture.ExecuteAsync(
                world.Database,
                $"update public.authoring_generation set state = 'canceled', outcome_code = 'canceled', finished_at = now(), started_at = now() - interval '11 minutes' where id = '{generationId:D}'");

            await RunAsync(world, generationId);

            world.Spy.InvokeCalls.ShouldBe(0);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_version where org_id = '{world.Org:D}'")).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'canceled' and outcome_code = 'canceled' and ai_run_id = '{generationId:D}' and cost_micro = 520")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);

            await RunAsync(world, generationId);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_CancelRacingFinish_LeavesOneTerminalStateNoDraftsAndPaidCost()
    {
        await using var world = await SeedWorldAsync();
        NpgsqlConnection? blocker = null;
        NpgsqlTransaction? lockTransaction = null;
        Task? release = null;
        Task? cancel = null;
        try
        {
            var started = await StartAsync(world);
            var generationId = started.Value!.GenerationId;
            world.Spy.OnInvoke = async _ =>
            {
                // Hold the target node so the first draft write rolls back, then cancel while settlement is in flight.
                blocker = new NpgsqlConnection(Fixture.OwnerConnectionString(world.Database));
                await blocker.OpenAsync(Token);
                lockTransaction = await blocker.BeginTransactionAsync(Token);
                await using (var lockCommand = new NpgsqlCommand(
                    "select 1 from public.feature_node where id = @id for update", blocker, lockTransaction))
                {
                    lockCommand.Parameters.AddWithValue("id", world.Node);
                    await lockCommand.ExecuteNonQueryAsync(Token);
                }

                var held = lockTransaction;
                release = Task.Run(async () =>
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(6500), Token);
                    await held.CommitAsync(Token);
                });
                cancel = Task.Run(() => Fixture.ExecuteAsync(
                    world.Database,
                    $"update public.authoring_generation set state = 'canceled', outcome_code = 'canceled', finished_at = now() where id = '{generationId:D}' and state = 'running'"));
            };

            await RunAsync(world, generationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_version where org_id = '{world.Org:D}'")).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state in ('succeeded', 'failed', 'blocked', 'canceled')")).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'canceled' and outcome_code = 'canceled' and ai_run_id = '{generationId:D}' and cost_micro = 500")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);

            await RunAsync(world, generationId);
            world.Spy.InvokeCalls.ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            if (cancel is not null)
            {
                await cancel;
            }

            if (release is not null)
            {
                await release;
            }

            if (lockTransaction is not null)
            {
                await lockTransaction.DisposeAsync();
            }

            if (blocker is not null)
            {
                await blocker.DisposeAsync();
            }

            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_TargetNodeKindChangedAfterStart_RefusesWithoutASend()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            var generationId = started.Value!.GenerationId;
            await Fixture.ExecuteAsync(
                world.Database,
                $"update public.feature_node set kind = 'module' where id = '{world.Node:D}'");

            await RunAsync(world, generationId);

            world.Spy.InvokeCalls.ShouldBe(0);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and outcome_code = 'error' and error ->> 'code' = 'input_unavailable' and ai_run_id is null and cost_micro = 0")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_SpendCapRefusal_BlocksAsBudgetExceededWithoutCall()
    {
        await using var world = await SeedWorldAsync(spy => spy.Refusal = AuthoringLlmRefusal.SpendCapReached);
        try
        {
            var started = await StartAsync(world);
            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'blocked' and outcome_code = 'budget_exceeded' and error ->> 'code' = 'ai_spend_cap_reached' and ai_run_id is null and cost_micro = 0")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.generation.create' and metadata ->> 'cost_micro' = '0'")).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_ProviderKeyUnavailableRefusal_BlocksAsErrorWithoutCall()
    {
        await using var world = await SeedWorldAsync(spy => spy.Refusal = AuthoringLlmRefusal.ProviderKeyUnavailable);
        try
        {
            var started = await StartAsync(world);
            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'blocked' and outcome_code = 'error' and error ->> 'code' = 'healing_unavailable' and ai_run_id is null and cost_micro = 0")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.generation.create' and metadata ->> 'cost_micro' = '0'")).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    private async Task SeedCallRowAsync(World world, Guid generationId) =>
        await Fixture.ExecuteAsync(
            world.Database,
            $"insert into public.healing_llm_call (id, org_id, project_id, purpose, model, prompt_version, status) values ('{generationId:D}', '{world.Org:D}', '{world.Project:D}', 'authoring_generation', 'small-model', 'v1', 'ok')");

    private async Task MarkRunningStaleAsync(World world, Guid generationId) =>
        await Fixture.ExecuteAsync(
            world.Database,
            $"update public.authoring_generation set state = 'running', started_at = now() - interval '11 minutes' where id = '{generationId:D}'");
}
