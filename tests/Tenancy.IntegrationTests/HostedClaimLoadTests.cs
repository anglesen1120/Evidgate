using System.Diagnostics;
using System.Globalization;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The hosted queue on real PostgreSQL: workers claiming together over the jobs of several organizations, the claim's
/// cost with a long queue, and which jobs the queue offers at all.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedClaimLoadTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private const int Workers = 20;

    [Fact]
    public async Task Claim_TwentyWorkersTogetherOverThreeOrganizations_LeaseEveryJobToOneWorker()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        // A limit above each organization's queue: this test is about one job going to one worker.
        await using var first = await StartAsync(database, limit: 10);
        await using var second = await StartAsync(database, limit: 10);
        await using var third = await StartAsync(database, limit: 10);
        var queued = new List<Guid>();
        foreach (var (hosted, jobs) in new[] { (first, 4), (second, 3), (third, 3) })
        {
            queued.AddRange((await QueueAsync(hosted, jobs)).Select(run => run.JobId));
        }

        var idle = await AddWorkersAsync(first, Workers);
        var held = new List<Guid>();

        // A worker offered only jobs others were taking answers no job and asks again, as the real one does.
        for (var round = 0; round < 10 && held.Count < queued.Count; round++)
        {
            var claims = await ClaimTogetherAsync(first.Client, idle);
            held.AddRange(claims.Where(claim => claim.Held is not null).Select(claim => claim.Held!.JobId));
            idle = [.. claims.Where(claim => claim.Held is null).Select(claim => claim.Worker)];
        }

        string.Join(',', held.Order()).ShouldBe(string.Join(',', queued.Order()));
        (await fixture.ScalarAsync<string>(
            database,
            """
            select count(*) || '/' || count(distinct job_id) || '/' || count(distinct hosted_worker_id)
              from public.job_lease where outcome = 'active'
            """)).ShouldBe("10/10/10");
        (await fixture.ScalarAsync<long>(database, "select count(*) from public.job where state = 'queued'"))
            .ShouldBe(0);
        (await ClaimTogetherAsync(first.Client, idle)).ShouldAllBe(claim => claim.Held == null);
    }

    [Fact]
    public async Task Claim_WithTenThousandQueuedRows_WalksTheQueueIndex()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database);
        var queued = await QueueAsync(hosted, 40);
        await fixture.ExecuteAsync(
            database,
            CopyJob(
                queued[0].JobId,
                copies: 10_000,
                shardBase: 1000,
                executor: "j.executor",
                pool: "null",
                createdAt: "now() + interval '1 hour' + n * interval '1 millisecond'"));
        await fixture.ExecuteAsync(database, "analyze public.job");
        var workers = await AddWorkersAsync(hosted, Workers);

        var latencies = new List<double>();
        var handedOut = 0;
        for (var round = 0; round < 2; round++)
        {
            var claims = await ClaimTogetherAsync(hosted.Client, workers);
            latencies.AddRange(claims.Select(claim => claim.Milliseconds));
            handedOut += claims.Count(claim => claim.Held is not null);
        }

        latencies.Sort();
        var p95 = latencies[(int)Math.Ceiling(latencies.Count * 0.95) - 1];
        var output = TestContext.Current.TestOutputHelper;
        output?.WriteLine(
            $"hosted claim p95 with 10,000 queued rows: {p95:F1} ms "
            + $"({latencies.Count} claims, {Workers} together, {handedOut} jobs handed out)");
        var plan = await PlanOfTheQueueReadAsync(database, workers[0].Id);
        output?.WriteLine(plan);
        handedOut.ShouldBeGreaterThan(0);
        plan.ShouldContain("job_hosted_queue_idx");
    }

    [Fact]
    public async Task Claim_OlderAgentJobsAheadInTheQueue_AreNeverOffered()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database);
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        // More than one read of the queue returns, so unfiltered agent jobs would hide the hosted one.
        await fixture.ExecuteAsync(
            database,
            CopyJob(
                queued.JobId,
                copies: 6,
                shardBase: 100,
                executor: "'agent'",
                pool: "gen_random_uuid()",
                createdAt: "now() - interval '1 hour' + n * interval '1 second'"));

        var offered = await fixture.ColumnAsync<string>(
            database, $"select job_id::text from evidgate_resolve.next_hosted_jobs('{worker.Id:D}', 'probe', 2)");

        string.Join(',', offered).ShouldBe(queued.JobId.ToString("D"));
        (await HostedChain.ClaimJobAsync(hosted.Client, worker)).JobId.ShouldBe(queued.JobId);
    }

    private Task<HostedRunWorld> StartAsync(string database, int? limit = null)
    {
        var configuration = HostedChain.Configuration();
        if (limit is { } jobs)
        {
            configuration["EVIDGATE:Hosted:ConcurrentJobsPerOrganization"] =
                jobs.ToString(CultureInfo.InvariantCulture);
        }

        return HostedRunWorld.StartAsync(fixture, hosts, configuration, database);
    }

    private static async Task<List<QueuedHostedRun>> QueueAsync(HostedRunWorld hosted, int count)
    {
        var runs = new List<QueuedHostedRun>(count);
        for (var index = 0; index < count; index++)
        {
            runs.Add(await HostedChain.QueueAsync(hosted));
        }

        return runs;
    }

    private static async Task<List<HostedWorkerCredential>> AddWorkersAsync(HostedRunWorld hosted, int count)
    {
        var workers = new List<HostedWorkerCredential>(count);
        for (var index = 0; index < count; index++)
        {
            workers.Add(await HostedChain.AddWorkerAsync(hosted));
        }

        return workers;
    }

    private static async Task<(HostedWorkerCredential Worker, HeldHostedJob? Held, double Milliseconds)[]>
        ClaimTogetherAsync(HttpClient client, IReadOnlyList<HostedWorkerCredential> workers)
    {
        using var gate = new SemaphoreSlim(0);
        var claims = workers
            .Select(async worker =>
            {
                await gate.WaitAsync(TestContext.Current.CancellationToken);
                var started = Stopwatch.GetTimestamp();
                var answer = await HostedChain.ClaimAsync(client, worker);
                var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                return (worker, HostedChain.HeldOf(answer), elapsed);
            })
            .ToArray();
        gate.Release(claims.Length);
        return await Task.WhenAll(claims);
    }

    /// <summary>
    /// Queued copies of one job, written by owner SQL with triggers and foreign keys skipped: the queue read only
    /// looks at the job and its run.
    /// </summary>
    internal static string CopyJob(
        Guid job, int copies, int shardBase, string executor, string pool, string createdAt) =>
        $"""
         begin;
         set local session_replication_role = replica;
         insert into public.job
             (id, org_id, run_id, shard_id, executor, pool_id, capability_requirement, job_spec_hash, side_effecting,
              run_namespace, queue_timeout_at, created_at)
         select gen_random_uuid(), j.org_id, j.run_id, 'shard-' || (n + {shardBase}), {executor}, {pool},
                j.capability_requirement, j.job_spec_hash, j.side_effecting, j.run_namespace,
                now() + interval '1 hour', {createdAt}
           from public.job j cross join generate_series(1, {copies}) n
          where j.id = '{job:D}';
         commit;
         """;

    /// <summary>The plan of the definer's own statement, its two parameters replaced by literals.</summary>
    private async Task<string> PlanOfTheQueueReadAsync(string database, Guid worker)
    {
        var body = await fixture.ScalarAsync<string>(
            database,
            "select prosrc from pg_proc where oid = 'evidgate_resolve.next_hosted_jobs(uuid, text, integer)'::regprocedure");
        var statement = body
            .Replace("p_worker", $"'{worker:D}'::uuid", StringComparison.Ordinal)
            .Replace("p_claim_key", "'plan'::text", StringComparison.Ordinal)
            .Replace("p_cap", "2", StringComparison.Ordinal);
        var lines = await fixture.ColumnAsync<string>(
            database, "explain (analyze, buffers, costs off) " + statement);
        return string.Join('\n', lines);
    }
}
