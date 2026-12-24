using System.Net;
using System.Text.Json;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringTestabilityIntegrationTests
{
    /// <summary>
    /// Two registrations of one project run while a test transaction holds the per-project measurement lock. Both
    /// join the lock queue (proved by pg_locks, not by timing), then the holder releases: the first measures only
    /// itself, the second runs after the first committed and its newest snapshot includes both.
    /// </summary>
    [Fact]
    public async Task Register_TwoParallelRegistrations_SecondWaitsOnLockAndNewestSnapshotIncludesBoth()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var caseA = await SeedCaseAsync(world, item, "TST-001", 2);
        var caseB = await SeedCaseAsync(world, item, "TST-002", 2);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");

        var lockKey = world.Project.ToString("D");
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var holding = await holder.BeginTransactionAsync(Token);
        await UseLockAsync(holder, holding, "select pg_advisory_xact_lock(7420, hashtext(@key))", lockKey);

        var first = RegisterScriptAsync(world, caseA, 1, bound: 1, unbound: 1, notApplicable: 0);
        var second = RegisterScriptAsync(world, caseB, 1, bound: 1, unbound: 1, notApplicable: 0);

        // Deterministic wait proof: both requests are queued on the project's lock while the holder still owns it.
        await WaitForLockWaitersAsync(world.Database, lockKey, expected: 2);
        (await SnapshotCountAsync(world)).ShouldBe(0, "no measurement can commit while the lock is held");

        await holding.RollbackAsync(Token);

        var answers = await Task.WhenAll(first, second);
        answers[0].Status.ShouldBe(HttpStatusCode.Created, answers[0].ErrorMessage);
        answers[1].Status.ShouldBe(HttpStatusCode.Created, answers[1].ErrorMessage);
        (await SnapshotCountAsync(world)).ShouldBe(2);

        // The newest snapshot is the one measured after both scripts committed: 2 cases, mean (1/2 + 1/2) = 50.
        var newest = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        newest.Status.ShouldBe(HttpStatusCode.OK, newest.ErrorMessage);
        newest.Body.GetProperty("score").GetInt32().ShouldBe(50);
        ShouldCounts(newest, bound: 2, notApplicable: 0, unbound: 2, cases: 2, casesWithoutElementSteps: 0);

        var older = await _fixture.ScalarAsync<long>(
            world.Database,
            $"""
            select (evidence_counts->>'cases')::bigint
              from public.project_testability_snapshot
             where project_id = '{world.Project:D}'
             order by measured_at asc, id asc
             limit 1
            """);
        older.ShouldBe(1, "the first holder measured only its own committed script");
    }

    private static async Task UseLockAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, string key)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("key", key);
        await command.ExecuteNonQueryAsync(Token);
    }

    /// <summary>Waits, bounded, until the project's advisory lock has the expected number of ungranted waiters.</summary>
    private async Task WaitForLockWaitersAsync(string database, string key, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            await using var connection = await _fixture.OpenSuperuserAsync(database);
            await using var command = new NpgsqlCommand(
                """
                select count(*)
                  from pg_locks
                 where locktype = 'advisory'
                   and classid = 7420
                   and objsubid = 2
                   and not granted
                   and objid::text::bigint = (hashtext(@key)::bigint + 4294967296) % 4294967296
                """,
                connection);
            command.Parameters.AddWithValue("key", key);
            var waiters = (long)(await command.ExecuteScalarAsync(Token))!;
            if (waiters >= expected)
            {
                return;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new InvalidOperationException($"expected {expected} lock waiter(s) for {key}, saw {waiters}");
            }

            await Task.Delay(50, Token);
        }
    }
}
