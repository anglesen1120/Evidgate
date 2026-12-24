using System.Net;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class UsageQuotaRaiseTests
{
    /// <summary>
    /// A plan assignment takes the plan lock, then the audit chain, then the organization's counter. A raise that held
    /// the counter before it waited for the chain would deadlock with it.
    /// </summary>
    [Fact]
    public async Task RaiseQuotaLimit_WhileAnAssignmentHoldsThePlanLock_WaitsWithoutHoldingTheCounter()
    {
        var token = TestContext.Current.CancellationToken;
        await using var world = await UsageQuotaWorld.StartAsync(_fixture, OperatorGateMode.Permitted);
        await world.SeedCounterAsync(new CounterSeed(Guid.CreateVersion7(), null, Period, "results", 1m, 10m));
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var transaction = await holder.BeginTransactionAsync(token);
        await ExecuteAsync(
            holder,
            $"""
            select pg_advisory_xact_lock(hashtext('usage_plan'), hashtext('{world.Org:D}'));
            select pg_advisory_xact_lock(hashtext('audit:{world.Org:D}'));
            """);

        var raise = world.PostRaiseAsync(
            new { period = Period, metric = "results", new_limit = 30m, reason = Reason });
        await world.WaitForBlockedByAsync(holder.ProcessID);
        await ExecuteAsync(
            holder, $"select 1 from public.quota_counter where org_id = '{world.Org:D}' for update");
        await transaction.CommitAsync(token);

        var answer = await raise;
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body.ToString());
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
