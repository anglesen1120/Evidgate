using System.Collections.Concurrent;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tasks.IntegrationTests;

/// <summary>
/// The parse queue's fair claim against real PostgreSQL: the per-org cap holds with two claimers on two
/// connections, the queue's advisory lock serialises them, a lease that ran out frees its slot, and only the
/// parse queue stops being a batch claim.
/// </summary>
[Collection(TasksSuite.Name)]
[Trait("Category", "Docker")]
public sealed partial class ParseQueueClaimTests(PostgresTasksFixture fixture, ITestOutputHelper output)
{
    private const string ParseType = TaskHandlerTypes.Recording;

    private static readonly string[] ParseTypes = [ParseType];

    private readonly PostgresTasksFixture _fixture = fixture;

    private readonly ITestOutputHelper _output = output;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Claim_OrgCap_HoldsWithTwoConcurrentClaimers_AndOrgBGoesNext()
    {
        const int cap = 2;
        var database = await _fixture.CreateDatabaseAsync();
        var owner = _fixture.OwnerConnectionString(database);
        var orgA = Guid.CreateVersion7();
        var orgB = Guid.CreateVersion7();
        var start = DateTime.UtcNow.AddMinutes(-10);

        await SeedRowsAsync(owner, ParseQueueSettings.QueueName, orgA, 50, "a", start);
        await SeedRowsAsync(owner, ParseQueueSettings.QueueName, orgB, 1, "b", start.AddSeconds(1));

        await using var host = TasksTestHost.Start(
            _fixture,
            database,
            services: services => services.AddSingleton(new ParseQueueSettings(cap)));

        // First pass: org A's oldest due row (both never served, so the oldest due row wins the tie).
        var first = await host.Claimer.ClaimAsync(ParseQueueSettings.QueueName, ParseTypes, batchSize: 50, Token);
        first.Count.ShouldBe(1, "the parse queue claims one row per pass whatever the batch size");
        first[0].OrgId.ShouldBe(orgA);
        (await ActiveForAsync(owner, orgA)).ShouldBe(1);

        // Second pass: org B, never served, goes before org A's second row.
        var second = await host.Claimer.ClaimAsync(ParseQueueSettings.QueueName, ParseTypes, batchSize: 50, Token);
        second.Count.ShouldBe(1);
        second[0].OrgId.ShouldBe(orgB);
        (await ActiveForAsync(owner, orgB)).ShouldBe(1);

        // Two claimers on two connections now race for the one free slot org A has left.
        var violations = new ConcurrentBag<int>();
        using var samplingStop = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!samplingStop.IsCancellationRequested)
            {
                var active = await MaxActiveAsync(owner);
                if (active > cap)
                {
                    violations.Add(active);
                }

                await Task.Delay(1, CancellationToken.None);
            }
        }, Token);

        var claimers = Enumerable.Range(0, 2)
            .Select(_ => Task.Run(() => host.Claimer.ClaimAsync(ParseQueueSettings.QueueName, ParseTypes, batchSize: 50, Token)))
            .ToArray();

        var results = await Task.WhenAll(claimers);
        await samplingStop.CancelAsync();
        await sampler;

        results.SelectMany(rows => rows).Count().ShouldBe(1, "only one slot was free for org A");
        (await ActiveForAsync(owner, orgA)).ShouldBe(cap);
        violations.ShouldBeEmpty("no sample may ever see an org over its cap");

        (await host.Claimer.ClaimAsync(ParseQueueSettings.QueueName, ParseTypes, batchSize: 50, Token))
            .ShouldBeEmpty("org A is at its cap and org B is done");
    }

    [Fact]
    public async Task Claim_HoldingTheQueueLock_BlocksTheOtherClaimerUntilCommit()
    {
        var database = await _fixture.CreateDatabaseAsync();
        var owner = _fixture.OwnerConnectionString(database);
        var org = Guid.CreateVersion7();
        await SeedRowsAsync(owner, ParseQueueSettings.QueueName, org, 1, "locked", DateTime.UtcNow.AddMinutes(-1));

        await using var host = TasksTestHost.Start(
            _fixture,
            database,
            services: services => services.AddSingleton(new ParseQueueSettings(1)));

        await using var holder = new NpgsqlConnection(_fixture.WorkerConnectionString(database));
        await holder.OpenAsync(Token);
        await using var transaction = await holder.BeginTransactionAsync(Token);

        await using (var lockCommand = new NpgsqlCommand(
            "select pg_advisory_xact_lock(7416, hashtext(@queue))",
            holder,
            transaction))
        {
            lockCommand.Parameters.AddWithValue("queue", ParseQueueSettings.QueueName);
            await lockCommand.ExecuteNonQueryAsync(Token);
        }

        var claim = host.Claimer.ClaimAsync(ParseQueueSettings.QueueName, ParseTypes, batchSize: 50, Token);
        await WaitForAdvisoryWaiterAsync(owner);

        claim.IsCompleted.ShouldBeFalse("a claimer waits for the queue lock the other transaction holds");

        await transaction.CommitAsync(Token);

        var rows = await claim.WaitAsync(TimeSpan.FromSeconds(30), Token);
        rows.Count.ShouldBe(1);
        rows[0].OrgId.ShouldBe(org);
    }

    [Fact]
    public async Task Claim_ExpiredLease_FreesTheSlot_AndEachTaskRunsOnce()
    {
        const int cap = 1;
        var database = await _fixture.CreateDatabaseAsync();
        var owner = _fixture.OwnerConnectionString(database);
        var org = Guid.CreateVersion7();
        await SeedRowsAsync(owner, ParseQueueSettings.QueueName, org, 3, "dead-worker", DateTime.UtcNow.AddMinutes(-5));

        await using var host = TasksTestHost.Start(
            _fixture,
            database,
            services: services => services.AddSingleton(new ParseQueueSettings(cap)));

        var held = await host.Claimer.ClaimAsync(ParseQueueSettings.QueueName, ParseTypes, batchSize: 50, Token);
        held.Count.ShouldBe(1);
        (await host.Claimer.ClaimAsync(ParseQueueSettings.QueueName, ParseTypes, batchSize: 50, Token))
            .ShouldBeEmpty("the org's only slot is held by the live lease");

        // The worker holding the lease dies without releasing it: the lease runs out.
        await TaskSql.ExecuteAsync(
            owner,
            "update public.task set locked_until = now() - interval '1 second' where id = @id",
            ("id", held[0].Id));

        // Three rows have to run: the stranded one comes back as its second attempt and the other two are claimed.
        for (var pass = 0; pass < 3; pass++)
        {
            (await host.Consumer.PollOnceAsync(ParseQueueSettings.QueueName, Token)).ShouldBe(1, $"run {pass}");
        }

        host.Recorder.TotalRuns.ShouldBe(3);
        host.Recorder.Runs.Values.ShouldAllBe(count => count == 1);
        (await TaskSql.ScalarAsync<int>(
            owner,
            "select count(*)::int from public.task where queue = 'parse' and state = 'done'")).ShouldBe(3);
        (await TaskSql.ScalarAsync<int>(
            owner,
            "select attempts from public.task where id = @id",
            ("id", held[0].Id))).ShouldBe(2, "the expired lease's row is redelivered as a second attempt");
    }

    [Fact]
    public async Task Claim_NonParseQueue_StillBatchClaims_WhileParseTakesOne()
    {
        var database = await _fixture.CreateDatabaseAsync();
        var owner = _fixture.OwnerConnectionString(database);
        var orgA = Guid.CreateVersion7();
        var orgB = Guid.CreateVersion7();
        var start = DateTime.UtcNow.AddMinutes(-10);

        await SeedRowsAsync(owner, ParseQueueSettings.QueueName, orgA, 5, "parse", start);
        await SeedRowsAsync(owner, "other-queue", orgA, 5, "other-a", start);
        await SeedRowsAsync(owner, "other-queue", orgB, 5, "other-b", start.AddSeconds(1));

        await using var host = TasksTestHost.Start(
            _fixture,
            database,
            services: services => services.AddSingleton(new ParseQueueSettings(2)));

        var other = await host.Claimer.ClaimAsync("other-queue", ParseTypes, batchSize: 50, Token);
        other.Count.ShouldBe(10, "every other queue keeps the batch claim");

        var parse = await host.Claimer.ClaimAsync(ParseQueueSettings.QueueName, ParseTypes, batchSize: 50, Token);
        parse.Count.ShouldBe(1, "only the parse queue is one row per pass");
    }

    [Fact]
    public async Task Claim_DefaultQueue_StillDrainsWaitingParseRowsUncapped()
    {
        var database = await _fixture.CreateDatabaseAsync();
        var owner = _fixture.OwnerConnectionString(database);
        var org = Guid.CreateVersion7();
        await SeedRowsAsync(owner, "default", org, 5, "waiting", DateTime.UtcNow.AddMinutes(-5));

        await using var host = TasksTestHost.Start(
            _fixture,
            database,
            services: services => services.AddSingleton(new ParseQueueSettings(1)));

        // The upgrade path: rows already waiting in `default` are drained by the default loop's batch claim, above
        // the parse cap, until the backlog has moved.
        (await host.Consumer.PollOnceAsync("default", Token))
            .ShouldBe(5, "waiting default rows drain through the batch claim, uncapped");
        (await TaskSql.ScalarAsync<int>(
            owner,
            "select count(*)::int from public.task where queue = 'default' and state = 'done'")).ShouldBe(5);

        (await host.Consumer.PollOnceAsync(ParseQueueSettings.QueueName, Token)).ShouldBe(0, "nothing was routed into parse here");
    }

    private static async Task SeedRowsAsync(
        string owner,
        string queue,
        Guid orgId,
        int count,
        string prefix,
        DateTime start,
        int maxAttempts = 8)
    {
        var seeded = await TaskSql.ExecuteAsync(
            owner,
            """
            insert into public.task
              (id, org_id, queue, task_type, payload, idempotency_key, state, attempts, max_attempts, available_at)
            select gen_random_uuid(),
                   @org_id,
                   @queue,
                   @task_type,
                   jsonb_build_object('value', @prefix || '-' || series.n),
                   @prefix || '-' || series.n,
                   'queued',
                   0,
                   @max_attempts,
                   @start + series.n * interval '1 millisecond'
              from generate_series(1, @count) as series(n)
            """,
            ("org_id", orgId),
            ("queue", queue),
            ("task_type", ParseType),
            ("prefix", prefix),
            ("count", count),
            ("max_attempts", maxAttempts),
            ("start", start));

        seeded.ShouldBe(count);
    }

    private static async Task<int> MaxActiveAsync(string owner)
    {
        var counts = await TaskSql.QueryAsync<int>(
            owner,
            "select count(*)::int from public.task where queue = 'parse' and state = 'active' and locked_until > now() group by org_id");

        return counts.Count == 0 ? 0 : counts.Max();
    }

    private static async Task<int> ActiveForAsync(string owner, Guid orgId)
    {
        var active = await TaskSql.ScalarAsync<int>(
            owner,
            "select count(*)::int from public.task where queue = 'parse' and org_id = @org_id and state = 'active' and locked_until > now()",
            ("org_id", orgId));

        return active;
    }

    private static async Task WaitForAdvisoryWaiterAsync(string owner)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        while (true)
        {
            var waiting = await TaskSql.ScalarAsync<int>(
                owner,
                """
                select count(*)::int
                  from pg_locks
                 where locktype = 'advisory'
                   and not granted
                   and database = (select oid from pg_database where datname = current_database())
                """);
            if (waiting is > 0)
            {
                return;
            }

            await Task.Delay(10, timeout.Token);
        }
    }
}
