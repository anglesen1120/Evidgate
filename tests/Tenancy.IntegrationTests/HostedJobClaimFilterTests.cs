using System.Net;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Mutant M1 and row 4's claim half: <c>JobLeaseSql.NextQueued</c> never returns a hosted job, even after the
/// database checks that forbid a hosted job from carrying a pool are dropped in a rolled-back owner transaction.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedJobClaimFilterTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task NextQueued_HostedJobWithAPool_IsNotReturned_WhileAnAgentJobIs()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var created = await hosted.CreateAsync();
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var hostedJob = await hosted.Fixture.ScalarAsync<Guid>(
            hosted.Database, $"select id from public.job where org_id = '{hosted.Org:D}'");
        var poolId = Guid.CreateVersion7();
        var agentJob = Guid.CreateVersion7();

        await using var connection = await fixture.OpenSuperuserAsync(hosted.Database);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await ExecuteAsync(
            connection,
            transaction,
            "insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability) "
            + $"values ('{poolId:D}', '{hosted.Org:D}', 'm1-pool', 1, '{{}}'::jsonb)");
        await ExecuteAsync(
            connection,
            transaction,
            "alter table public.job disable trigger job_guard; "
            + "alter table public.job drop constraint job_executor_pool_check; "
            + $"update public.job set pool_id = '{poolId:D}' where id = '{hostedJob:D}'; "
            + "insert into public.job (id, org_id, run_id, shard_id, executor, pool_id, capability_requirement, "
            + "job_spec_hash, side_effecting, run_namespace, queue_timeout_at, state, epoch) "
            + $"select '{agentJob:D}', org_id, run_id, 'shard-2', 'agent', pool_id, capability_requirement, "
            + "job_spec_hash, side_effecting, run_namespace, now() + interval '5 minutes', 'queued', 0 "
            + $"from public.job where id = '{hostedJob:D}'");

        var returned = await NextQueuedAsync(connection, transaction, hosted.Org, poolId);
        returned.ShouldBe(agentJob);
        returned.ShouldNotBe(hostedJob);
        await transaction.RollbackAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task NextQueued_RealPoolAgainstAHostedJob_ReturnsNothing_UntilAnAgentJobOfThatPoolExists()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var created = await hosted.CreateAsync();
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var hostedJob = await hosted.Fixture.ScalarAsync<Guid>(
            hosted.Database, $"select id from public.job where org_id = '{hosted.Org:D}'");
        var poolId = Guid.CreateVersion7();
        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            "insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability) "
            + $"values ('{poolId:D}', '{hosted.Org:D}', 'real-pool', 1, '{{}}'::jsonb)");
        var agentJob = Guid.CreateVersion7();

        await using (var empty = await fixture.OpenSuperuserAsync(hosted.Database))
        await using (var transaction = await empty.BeginTransactionAsync(TestContext.Current.CancellationToken))
        {
            (await NextQueuedCountAsync(empty, transaction, hosted.Org, poolId)).ShouldBe(0);
            await transaction.RollbackAsync(TestContext.Current.CancellationToken);
        }

        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            $"insert into public.job (id, org_id, run_id, shard_id, executor, pool_id, capability_requirement, "
            + "job_spec_hash, side_effecting, run_namespace, queue_timeout_at, state, epoch) "
            + $"select '{agentJob:D}', org_id, run_id, 'shard-3', 'agent', '{poolId:D}', capability_requirement, "
            + "job_spec_hash, side_effecting, run_namespace, now() + interval '5 minutes', 'queued', 0 "
            + $"from public.job where id = '{hostedJob:D}'");
        await using (var withAgent = await fixture.OpenSuperuserAsync(hosted.Database))
        await using (var transaction = await withAgent.BeginTransactionAsync(TestContext.Current.CancellationToken))
        {
            (await NextQueuedAsync(withAgent, transaction, hosted.Org, poolId)).ShouldBe(agentJob);
            await transaction.RollbackAsync(TestContext.Current.CancellationToken);
        }
    }

    private static async Task<Guid?> NextQueuedAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid org, Guid pool)
    {
        var rows = await NextQueuedIdsAsync(connection, transaction, org, pool);
        rows.Count.ShouldBeLessThanOrEqualTo(1);
        return rows.Count == 0 ? null : rows[0];
    }

    private static async Task<int> NextQueuedCountAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid org, Guid pool) =>
        (await NextQueuedIdsAsync(connection, transaction, org, pool)).Count;

    private static async Task<List<Guid>> NextQueuedIdsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid org, Guid pool)
    {
        await using var command = new NpgsqlCommand(JobLeaseSql.NextQueued, connection, transaction);
        command.Parameters.AddWithValue("org_id", org);
        command.Parameters.AddWithValue("pool_id", pool);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
