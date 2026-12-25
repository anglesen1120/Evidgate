using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Claims racing each other: one job, one lease, and the request durations are reported, never asserted.</summary>
public sealed partial class JobClaimTests
{
    [Fact]
    public async Task Claim_FiftyParallelForOneJob_ExactlyOneCarriesIt()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agents = await SeedAgentsAsync(world, pool, count: 5);
        var job = await world.SeedJobAsync(pool);

        var answers = await RaceAsync(world, agents, 50, url: "/v1/agents/jobs/claim");

        var handed = answers.Where(answer => !IsEmpty(answer))
            .Select(answer => Held(answer.Answer).GetProperty("job_id").GetGuid()).ToList();
        handed.ShouldBe([job]);
        answers.Count(IsEmpty).ShouldBe(49);
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Epoch.ShouldBe(1);
        (await world.JobAsync(job)).ShouldBe(new JobRow("leased", 1, 2));
        (await AuditAsync(world, "job.claim", job)).ShouldBe(1);
        Report("one job, fifty claims", answers.Select(answer => answer.Elapsed));
    }

    [Fact]
    public async Task Claim_FiftyParallelForTwentyJobs_TwentyDistinctJobsThirtyNulls()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agents = await SeedAgentsAsync(world, pool, count: 5);
        var seeded = new HashSet<Guid>();
        for (var i = 0; i < 20; i++)
        {
            seeded.Add(await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(30 - i)));
        }

        var answers = await RaceAsync(world, agents, 50, url: "/v1/agents/jobs/claim");

        var handed = answers.Where(answer => !IsEmpty(answer))
            .Select(answer => Held(answer.Answer).GetProperty("job_id").GetGuid()).ToList();
        handed.Count.ShouldBe(20);
        handed.Distinct().Count().ShouldBe(20);
        handed.ShouldBe(seeded, ignoreOrder: true);
        answers.Count(IsEmpty).ShouldBe(30);
        foreach (var job in handed)
        {
            (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("active");
        }

        (await world.CountAsync(
            $"select count(*) from public.job_lease l join public.job j on j.org_id = l.org_id and j.id = l.job_id "
            + $"where j.org_id = '{world.Org:D}' and j.pool_id = '{pool:D}'")).ShouldBe(20);
        Report("twenty jobs, fifty claims", answers.Select(answer => answer.Elapsed));
    }

    [Fact]
    public async Task Claim_LockedHeadJob_IsSkipped_ForTheNextQueuedJob()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var head = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(300));
        var next = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(60));
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var held = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var command = new NpgsqlCommand(
            $"select id from public.job where id = '{head:D}' for update", holder, held))
        {
            await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        }

        // A claim that waits on a row another transaction holds would stall here; a bounded wait turns the stall
        // into a failed test.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/agents/jobs/claim");
        JobLeaseWorld.As(agent)(request.Headers);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        using var response = await world.Client.SendAsync(request, timeout.Token);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var body = JsonDocument.Parse(text);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        body.RootElement.GetProperty("job").GetProperty("job_id").GetGuid().ShouldBe(next);
        (await world.JobAsync(head)).State.ShouldBe("queued");
        (await world.LeasesAsync(next)).ShouldHaveSingleItem().Outcome.ShouldBe("active");
    }

    private static async Task<List<LeaseAgent>> SeedAgentsAsync(JobLeaseWorld world, Guid pool, int count)
    {
        var agents = new List<LeaseAgent>();
        for (var i = 0; i < count; i++)
        {
            agents.Add(await world.SeedAgentAsync(pool));
        }

        return agents;
    }

    /// <summary>Holds every request at a gate and releases them together, so the claims meet on the database.</summary>
    private static async Task<List<RacedAnswer>> RaceAsync(
        JobLeaseWorld world, List<LeaseAgent> agents, int requests, string url)
    {
        using var release = new SemaphoreSlim(0);
        var calls = new List<Task<RacedAnswer>>();
        for (var i = 0; i < requests; i++)
        {
            calls.Add(ClaimWhenReleasedAsync(world, agents[i % agents.Count], url, release));
        }

        release.Release(requests);

        return [.. await Task.WhenAll(calls)];
    }

    private static async Task<RacedAnswer> ClaimWhenReleasedAsync(
        JobLeaseWorld world, LeaseAgent agent, string url, SemaphoreSlim release)
    {
        await release.WaitAsync(TestContext.Current.CancellationToken);
        var started = Stopwatch.GetTimestamp();
        var answer = await world.Client.SendAsync(
            HttpMethod.Post, url, JobLeaseWorld.As(agent), body: null, idempotencyKey: Guid.NewGuid().ToString("N"));

        return new RacedAnswer(answer, Stopwatch.GetElapsedTime(started));
    }

    private static bool IsEmpty(RacedAnswer raced)
    {
        raced.Answer.Status.ShouldBe(HttpStatusCode.OK, raced.Answer.Body.GetRawText());

        return raced.Answer.Body.GetProperty("job").ValueKind == JsonValueKind.Null;
    }

    private void Report(string what, IEnumerable<TimeSpan> durations)
    {
        var ordered = durations.Select(duration => duration.TotalMilliseconds).Order().ToArray();
        var median = ordered[ordered.Length / 2];
        var p95 = ordered[(int)Math.Ceiling(ordered.Length * 0.95) - 1];
        _output.WriteLine($"{what}: median {median:F1} ms, p95 {p95:F1} ms, max {ordered[^1]:F1} ms");
    }

    private sealed record RacedAnswer(ApiAnswer Answer, TimeSpan Elapsed);
}
