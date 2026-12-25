using System.Diagnostics;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The sweep beside a writer that holds the job row: it waits, then judges the lease the writer left.</summary>
public sealed partial class ExpiredLeaseSweepTests
{
    private static readonly TimeSpan BlockedLimit = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData("for share", false)]
    [InlineData("for update", true)]
    public async Task Sweep_WaitsForAHeldJob_ThenFreesItUnlessTheHolderExtendedTheLease(
        string holdMode, bool holderExtends)
    {
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        await world.SeedJobAsync(pool);
        var (job, lease, _) = await world.ClaimAndMoveEndAsync(agent, TimeSpan.FromSeconds(-5));
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var held = await holder.BeginTransactionAsync(Token);
        await ExecuteHeldAsync(holder, $"select 1 from public.job where id = '{job:D}' {holdMode}");
        if (holderExtends)
        {
            await ExecuteHeldAsync(
                holder,
                $"update public.job_lease set expires_at = now() + interval '90 seconds' where id = '{lease:D}'");
        }

        var sweep = world.OrgSweepHandler().SweepOrganizationAsync(world.Org, Token);
        await WaitUntilBlockingAsync(world.Database, holder.ProcessID, sweep);
        await held.CommitAsync(Token);
        await sweep;

        (await world.JobAsync(job)).State.ShouldBe(holderExtends ? "leased" : "queued");
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe(holderExtends ? "active" : "expired");
        (await world.AuditCountAsync("job.lease_expire", job)).ShouldBe(holderExtends ? 0 : 1);
    }

    private static async Task ExecuteHeldAsync(NpgsqlConnection holder, string sql)
    {
        await using var command = new NpgsqlCommand(sql, holder);
        await command.ExecuteNonQueryAsync(Token);
    }

    // The wait is read from the server: a sweep that ends first never met the holder's lock.
    private async Task WaitUntilBlockingAsync(string database, int holderPid, Task sweep)
    {
        await using var observer = await _fixture.OpenSuperuserAsync(database);
        await using var waiting = new NpgsqlCommand(
            $"select count(*) from pg_stat_activity where {holderPid} = any(pg_blocking_pids(pid))", observer);
        var elapsed = Stopwatch.StartNew();
        while ((long)(await waiting.ExecuteScalarAsync(Token))! == 0)
        {
            sweep.IsCompleted.ShouldBeFalse("the sweep ended without waiting for the held job");
            elapsed.Elapsed.ShouldBeLessThan(BlockedLimit);
            await Task.Delay(TimeSpan.FromMilliseconds(25), Token);
        }
    }
}
