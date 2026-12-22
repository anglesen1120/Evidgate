using System.Globalization;
using Evidgate.Modules.Healing.Contracts;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The run path's failure edges: a stale running lease, a gateway that throws after the claim, and a settlement
/// whose first audit write finds the org's audit chain busy until the retry succeeds.
/// </summary>
public sealed partial class AuthoringChecklistGenerationTests
{
    [Fact]
    public async Task Run_LongRequirement_IsSentAsOneWholeInput()
    {
        var requirement = new string('a', 40_000) + " end of requirement";
        await using var world = await SeedWorldAsync(requirement: requirement);
        try
        {
            IReadOnlyList<AuthoringLlmInput> sent = [];
            world.Spy.OnInvoke = call =>
            {
                sent = call.Inputs;
                return Task.CompletedTask;
            };
            var started = await StartAsync(world);

            await RunAsync(world, started.Value!.GenerationId);

            sent.Where(input => input.SourceId.StartsWith("intake:", StringComparison.Ordinal))
                .ShouldHaveSingleItem().Text.ShouldBe(requirement);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_DraftWriteBlockedByANodeLock_RetriesAndKeepsTheOnePaidAnswer()
    {
        await using var world = await SeedWorldAsync();
        NpgsqlConnection? blocker = null;
        NpgsqlTransaction? lockTransaction = null;
        Task? release = null;
        try
        {
            var started = await StartAsync(world);
            world.Spy.OnInvoke = async _ =>
            {
                // Hold the target node past the writer's 5 s lock timeout, so the first draft write rolls back.
                blocker = new NpgsqlConnection(fixture.OwnerConnectionString(world.Database));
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
            };

            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(2);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'succeeded' and cost_micro = 500")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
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
    public async Task Run_StaleRunningLease_FailsGenerationInterruptedWithoutCall()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            await fixture.ExecuteAsync(
                world.Database,
                $"update public.authoring_generation set state = 'running', started_at = now() - interval '11 minutes' where id = '{started.Value!.GenerationId:D}'");

            await RunAsync(world, started.Value.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(0);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and outcome_code = 'error' and error ->> 'code' = 'generation_interrupted'")).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and ai_run_id is null and cost_micro = 0 and finished_at is not null")).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.healing_llm_call where org_id = '{world.Org:D}'")).ShouldBe(0);
            (await LedgerAsync(world)).ShouldBe(0);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_GatewayThrowsAfterClaim_FailsLlmCallFailedAndRedeliveryCallsNothing()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            world.Spy.Throw = new InvalidOperationException("provider transport failed");

            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and outcome_code = 'error' and error ->> 'code' = 'llm_call_failed'")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);

            await RunAsync(world, started.Value.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(0);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_SettleFindsAuditChainBusy_RetriesAndSucceedsWithOneCall()
    {
        await using var world = await SeedWorldAsync();
        NpgsqlConnection? blocker = null;
        NpgsqlTransaction? lockTransaction = null;
        Task? release = null;
        try
        {
            var started = await StartAsync(world);
            world.Spy.OnInvoke = async _ =>
            {
                // Take the org's audit chain on a second connection for longer than the writer's 2 s lock timeout:
                // the first settlement attempt fails busy and the retry waits out the remaining hold.
                blocker = new NpgsqlConnection(fixture.OwnerConnectionString(world.Database));
                await blocker.OpenAsync(Token);
                lockTransaction = await blocker.BeginTransactionAsync(Token);
                await using (var lockCommand = new NpgsqlCommand(
                    "select pg_advisory_xact_lock(hashtext('audit:' || @org))", blocker, lockTransaction))
                {
                    lockCommand.Parameters.AddWithValue("org", world.Org.ToString("D", CultureInfo.InvariantCulture));
                    await lockCommand.ExecuteNonQueryAsync(Token);
                }

                var held = lockTransaction;
                release = Task.Run(async () =>
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(3600), Token);
                    await held.CommitAsync(Token);
                });
            };

            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(2);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'succeeded' and outcome_code = 'ok' and ai_run_id = '{started.Value!.GenerationId:D}' and cost_micro = 500")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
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
}
