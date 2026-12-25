using System.Net;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class JobCancelTests
{
    // Holds one owner-side row lock so the two requests wait in a known order; committing releases both.
    private sealed class LockBlocker : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;
        private readonly NpgsqlTransaction _transaction;

        private LockBlocker(NpgsqlConnection connection, NpgsqlTransaction transaction)
        {
            _connection = connection;
            _transaction = transaction;
        }

        internal int ProcessId => _connection.ProcessID;

        internal static async Task<LockBlocker> HoldAsync(PostgresTenancyFixture fixture, string database, string sql)
        {
            var connection = await fixture.OpenSuperuserAsync(database).ConfigureAwait(false);
            var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken)
                .ConfigureAwait(false);
            try
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = sql;
                await command.ExecuteScalarAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
                return new LockBlocker(connection, transaction);
            }
            catch
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        internal Task ReleaseAsync() => _transaction.CommitAsync(TestContext.Current.CancellationToken);

        public async ValueTask DisposeAsync()
        {
            await _transaction.DisposeAsync().ConfigureAwait(false);
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task CancelThenClaim_WhileRunRowLocked_CancelWinsAndClaimGetsNoJob()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);

        await using var blocker = await LockBlocker.HoldAsync(
            _fixture, world.Database, $"select id from public.run where id = '{run:D}' for update");
        var cancel = world.CancelRunAsync(run);
        await WaitBlockedAsync(world, blocker.ProcessId, 1, cancel);

        var claimAnswer = await world.ClaimAsync(agent)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        claimAnswer.Status.ShouldBe(HttpStatusCode.OK, claimAnswer.ErrorMessage);
        HeartbeatSteps.ClaimedJob(claimAnswer).HasValue.ShouldBeFalse("the locked run hides its job from a claim");

        await blocker.ReleaseAsync();
        var cancelled = await cancel.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        cancelled.Status.ShouldBe(HttpStatusCode.Accepted, cancelled.ErrorMessage);
        (await world.JobAsync(job)).State.ShouldBe("canceled");
        await world.ShouldHaveNothingOpenAsync(run);
    }

    [Fact]
    public async Task ClaimThenCancel_WhileClaimWaitsOnIdentityRow_ClaimWinsAndCancelReleasesIt()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);

        await using var blocker = await LockBlocker.HoldAsync(
            _fixture, world.Database,
            $"select id from public.service_identity where id = '{agent.IdentityId:D}' for update");
        var claim = world.ClaimAsync(agent);
        await WaitBlockedAsync(world, blocker.ProcessId, 1, claim);

        var cancel = world.CancelRunAsync(run);
        await WaitBlockedAsync(world, blocker.ProcessId, 2, claim, cancel);

        await blocker.ReleaseAsync();
        var claimed = await claim.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var cancelled = await cancel.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        claimed.Status.ShouldBe(HttpStatusCode.OK, claimed.ErrorMessage);
        HeartbeatSteps.ClaimedJob(claimed).HasValue.ShouldBeTrue("the claim won the race for the job");
        cancelled.Status.ShouldBe(HttpStatusCode.Accepted, cancelled.ErrorMessage);
        (await world.JobAsync(job)).State.ShouldBe("canceled");
        await world.ShouldHaveNothingOpenAsync(run);
    }

    [Fact]
    public async Task CancelThenHeartbeat_WhileLeaseRowLocked_CancelReleasesAndHeartbeat409()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();

        await using var blocker = await LockBlocker.HoldAsync(
            _fixture, world.Database,
            $"select id from public.job_lease where id = '{held.LeaseId:D}' for update");
        var cancel = world.CancelRunAsync(held.Run);
        await WaitBlockedAsync(world, blocker.ProcessId, 1, cancel);

        var beat = world.BeatAsync(held);
        await WaitBlockedAsync(world, blocker.ProcessId, 2, cancel, beat);

        await blocker.ReleaseAsync();
        var cancelled = await cancel.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var beatAnswer = await beat.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        cancelled.Status.ShouldBe(HttpStatusCode.Accepted, cancelled.ErrorMessage);
        beatAnswer.Status.ShouldBe(HttpStatusCode.Conflict, beatAnswer.ErrorMessage);
        beatAnswer.ErrorCode.ShouldBe("job_finished");
        (await world.JobAsync(held.JobId)).State.ShouldBe("canceled");
        await world.ShouldHaveNothingOpenAsync(held.Run);
    }

    [Fact]
    public async Task HeartbeatThenCancel_WhileHeartbeatWaitsOnLeaseRow_HeartbeatWinsAndCancelReleases()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();

        await using var blocker = await LockBlocker.HoldAsync(
            _fixture, world.Database,
            $"select id from public.job_lease where id = '{held.LeaseId:D}' for update");
        var beat = world.BeatAsync(held);
        await WaitBlockedAsync(world, blocker.ProcessId, 1, beat);

        var cancel = world.CancelRunAsync(held.Run);
        await WaitBlockedAsync(world, blocker.ProcessId, 2, beat, cancel);

        await blocker.ReleaseAsync();
        var beatAnswer = await beat.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var cancelled = await cancel.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        beatAnswer.Status.ShouldBe(HttpStatusCode.OK, beatAnswer.ErrorMessage);
        cancelled.Status.ShouldBe(HttpStatusCode.Accepted, cancelled.ErrorMessage);
        (await world.JobAsync(held.JobId)).State.ShouldBe("canceled");
        await world.ShouldHaveNothingOpenAsync(held.Run);
    }

    [Fact]
    public async Task HeartbeatFinishThenCancel_LeavesFinishedJobAndCompletedLeaseUntouched()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();

        await using var blocker = await LockBlocker.HoldAsync(
            _fixture, world.Database,
            $"select id from public.job_lease where id = '{held.LeaseId:D}' for update");
        var beat = world.BeatAsync(held, "finished");
        await WaitBlockedAsync(world, blocker.ProcessId, 1, beat);

        var cancel = world.CancelRunAsync(held.Run);
        await WaitBlockedAsync(world, blocker.ProcessId, 2, beat, cancel);

        await blocker.ReleaseAsync();
        var beatAnswer = await beat.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var cancelled = await cancel.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        beatAnswer.Status.ShouldBe(HttpStatusCode.OK, beatAnswer.ErrorMessage);
        cancelled.Status.ShouldBe(HttpStatusCode.Accepted, cancelled.ErrorMessage);
        (await world.JobAsync(held.JobId)).State.ShouldBe("finished");
        (await world.LeasesAsync(held.JobId)).Single().Outcome.ShouldBe("completed");
        (await world.AuditAsync("job.cancel", held.JobId)).ShouldBe(0);
        await world.ShouldHaveNothingOpenAsync(held.Run);
    }

    [Fact]
    public async Task CancelAndClaim_UnforcedConcurrentRounds_LeaveNoOpenJobOrLease()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);

        for (var round = 0; round < 8; round++)
        {
            var run = await world.SeedRunAsync();
            var job = await world.SeedJobAsync(pool, runId: run);
            var answers = await Task.WhenAll(world.ClaimAsync(agent), world.CancelRunAsync(run));

            answers[0].Status.ShouldBe(HttpStatusCode.OK, $"round {round}: claim");
            answers[1].Status.ShouldBe(HttpStatusCode.Accepted, $"round {round}: cancel");
            (await world.JobAsync(job)).State.ShouldBe("canceled", $"round {round}: the queued job is canceled");
            await world.ShouldHaveNothingOpenAsync(run);
        }
    }

    [Fact]
    public async Task CancelAndHeartbeat_UnforcedConcurrentRounds_LeaveNoOpenJobOrLease()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);

        for (var round = 0; round < 8; round++)
        {
            var run = await world.SeedRunAsync();
            var job = await world.SeedJobAsync(pool, runId: run);
            var held = await world.ClaimNextAsync(agent, run, job);
            var answers = await Task.WhenAll(world.BeatAsync(held), world.CancelRunAsync(run));

            answers[0].Status.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);
            if (answers[0].Status == HttpStatusCode.Conflict)
            {
                answers[0].ErrorCode.ShouldBe("job_finished", $"round {round}: heartbeat");
            }

            answers[1].Status.ShouldBe(HttpStatusCode.Accepted, $"round {round}: cancel");
            (await world.JobAsync(job)).State.ShouldBe("canceled", $"round {round}: cancel wins");
            await world.ShouldHaveNothingOpenAsync(run);
        }
    }

    private static async Task WaitBlockedAsync(JobLeaseWorld world, int blockerPid, int expected, params Task[] pending)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while (await world.CountAsync(WaitersSql(blockerPid)) < expected)
        {
            pending.All(task => !task.IsCompleted).ShouldBeTrue("the requests wait while the lock is held");
            // Poll interval only: the loop ends once Postgres reports the waiter behind the blocker.
            await Task.Delay(20, timeout.Token);
        }
    }

    private static string WaitersSql(int blockerPid) =>
        $"""
         with recursive waiters as (
             select a.pid
               from pg_stat_activity a
              where a.datname = current_database()
                and a.wait_event_type = 'Lock'
                and pg_blocking_pids(a.pid) @> array[{blockerPid}]::integer[]
             union
             select a.pid
               from pg_stat_activity a
               join waiters w on pg_blocking_pids(a.pid) @> array[w.pid]::integer[]
              where a.datname = current_database()
                and a.wait_event_type = 'Lock'
         )
         select count(*) from waiters
         """;
}
