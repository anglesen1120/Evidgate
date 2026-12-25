using System.Net;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>A pool's concurrency cap: claims racing at it never hold more live leases than it allows.</summary>
public sealed partial class JobClaimTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Claim_TwentyParallelForTwentyJobs_NeverHoldsMoreLiveLeasesThanTheCap(int cap)
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync(cap: cap);
        var agents = await SeedAgentsAsync(world, pool, count: 5);
        var seeded = new List<Guid>();
        for (var i = 0; i < 20; i++)
        {
            seeded.Add(await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(30 - i)));
        }

        var answers = await RaceAsync(world, agents, 20, url: "/v1/agents/jobs/claim");

        var handed = answers.Where(answer => !IsEmpty(answer))
            .Select(answer => Held(answer.Answer).GetProperty("job_id").GetGuid()).ToList();
        handed.Count.ShouldBe(cap);
        handed.Distinct().Count().ShouldBe(cap);
        handed.ShouldBe(seeded.Take(cap), ignoreOrder: true);
        answers.Count(answer => answer.Answer.Body.GetProperty("job").ValueKind == System.Text.Json.JsonValueKind.Null)
            .ShouldBe(20 - cap);
        (await PeakLiveLeasesAsync(world, pool)).ShouldBe(cap);
        (await world.CountAsync(
            $"select count(*) from public.job_lease l join public.job j on j.org_id = l.org_id and j.id = l.job_id "
            + $"where j.org_id = '{world.Org:D}' and j.pool_id = '{pool:D}' and l.outcome = 'active'")).ShouldBe(cap);
        (await world.CountAsync(
            $"select count(*) from public.job where org_id = '{world.Org:D}' and pool_id = '{pool:D}' "
            + "and state = 'queued'")).ShouldBe(20 - cap);
        Report("cap " + cap + ", twenty jobs, twenty claims", answers.Select(answer => answer.Elapsed));
    }

    [Fact]
    public async Task Claim_CapOne_AfterAFinishedJob_TheNextClaimTakesTheNextJob()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync(cap: 1);
        var agent = await world.SeedAgentAsync(pool);
        var first = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(60));
        var second = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(30));
        var held = Held(await world.ClaimAsync(agent));
        ShouldBeEmpty(await world.ClaimAsync(agent));

        var beat = await world.HeartbeatAsync(
            agent, first, held.GetProperty("lease_id").GetGuid(), held.GetProperty("epoch").GetInt32(), "finished");
        beat.Status.ShouldBe(HttpStatusCode.OK, beat.ErrorMessage);

        JobId(await world.ClaimAsync(agent)).ShouldBe(second);
        (await PeakLiveLeasesAsync(world, pool)).ShouldBe(1);
    }

    [Fact]
    public async Task Claim_ExpiredLease_FreesItsSlotInTheSameClaim()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync(cap: 1);
        var agent = await world.SeedAgentAsync(pool);
        var first = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(60));
        var second = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(30));
        var held = Held(await world.ClaimAsync(agent));
        await world.SetLeaseEndAsync(held.GetProperty("lease_id").GetGuid(), TimeSpan.FromSeconds(-5));

        var reclaimed = Held(await world.ClaimAsync(agent));

        reclaimed.GetProperty("job_id").GetGuid().ShouldBe(first);
        reclaimed.GetProperty("epoch").GetInt32().ShouldBe(2);
        (await world.JobAsync(second)).ShouldBe(new JobRow("queued", 0, 1));
        var leases = await world.LeasesAsync(first);
        leases.Count.ShouldBe(2);
        leases[0].Outcome.ShouldBe("expired");
        leases[1].Outcome.ShouldBe("active");
    }

    [Fact]
    public async Task Claim_CapLoweredBelowHeld_StopsNothingRunning_AndWaitsUntilTheCapFrees()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync(cap: 3);
        var agent = await world.SeedAgentAsync(pool);
        var jobs = new List<Guid>();
        var held = new List<(Guid Job, Guid Lease, int Epoch)>();
        for (var i = 0; i < 4; i++)
        {
            jobs.Add(await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(40 - i)));
        }

        for (var i = 0; i < 3; i++)
        {
            var answer = Held(await world.ClaimAsync(agent));
            held.Add((answer.GetProperty("job_id").GetGuid(), answer.GetProperty("lease_id").GetGuid(),
                answer.GetProperty("epoch").GetInt32()));
        }

        await world.ExecuteAsync($"update public.agent_pool set concurrency_cap = 1 where id = '{pool:D}'");
        ShouldBeEmpty(await world.ClaimAsync(agent));

        // Two running jobs still exceed the lowered cap, so the fourth job waits until both report finished.
        foreach (var beaten in held.Take(2))
        {
            (await world.HeartbeatAsync(agent, beaten.Job, beaten.Lease, beaten.Epoch, "finished")).Status
                .ShouldBe(HttpStatusCode.OK);
        }

        ShouldBeEmpty(await world.ClaimAsync(agent));
        (await world.HeartbeatAsync(agent, held[2].Job, held[2].Lease, held[2].Epoch, "finished")).Status
            .ShouldBe(HttpStatusCode.OK);
        JobId(await world.ClaimAsync(agent)).ShouldBe(jobs[3]);
    }

    [Fact]
    public async Task Claim_ParallelWithALockedHead_SkipsItAndHandsOutOldestFirst()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync(cap: 10);
        var agents = await SeedAgentsAsync(world, pool, count: 3);
        var head = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(400));
        var second = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(300));
        var third = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(200));
        var fourth = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(100));
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var held = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var command = new NpgsqlCommand(
            $"select id from public.job where id = '{head:D}' for update", holder, held))
        {
            await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        }

        var answers = await RaceAsync(world, agents, 3, url: "/v1/agents/jobs/claim");

        var handed = answers.Where(answer => !IsEmpty(answer))
            .Select(answer => Held(answer.Answer).GetProperty("job_id").GetGuid()).ToList();
        handed.ShouldBe([second, third, fourth], ignoreOrder: true);
        (await world.JobAsync(head)).State.ShouldBe("queued");
        await held.RollbackAsync(TestContext.Current.CancellationToken);

        JobId(await world.ClaimAsync(agents[0])).ShouldBe(head);
    }

    /// <summary>The most leases of <paramref name="pool"/> whose [leased_at, end) intervals overlap at one instant.</summary>
    private static Task<long> PeakLiveLeasesAsync(JobLeaseWorld world, Guid pool) =>
        world.CountAsync(
            $"""
             select coalesce(max(live), 0)
               from (select (select count(*)
                               from public.job_lease b
                               join public.job jb on jb.org_id = b.org_id and jb.id = b.job_id
                              where jb.org_id = '{world.Org:D}' and jb.pool_id = '{pool:D}'
                                and b.leased_at <= a.leased_at
                                and (case when b.outcome = 'active' then b.expires_at
                                          else least(b.expires_at, b.updated_at) end) > a.leased_at) as live
                       from public.job_lease a
                       join public.job ja on ja.org_id = a.org_id and ja.id = a.job_id
                      where ja.org_id = '{world.Org:D}' and ja.pool_id = '{pool:D}') peaks
             """);
}
