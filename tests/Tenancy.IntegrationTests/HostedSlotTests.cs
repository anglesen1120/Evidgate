using System.Globalization;
using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// An organization's execution slots and the turn order between organizations, over the real claim route on
/// PostgreSQL. A slot is a live hosted lease.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedSlotTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Claim_TwentyAtOnceForOneOrganizationWithThirtyQueued_LeasesExactlyItsTwoSlots()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database);
        await QueueAsync(hosted, 30);
        var workers = await AddWorkersAsync(hosted, 22);

        var first = await ClaimTogetherAsync(hosted.Client, workers.Take(20));

        first.Count.ShouldBe(2);
        (await LiveLeasesAsync(hosted)).ShouldBe(2);

        // One job ends: exactly one more starts.
        (await HostedChain.HeartbeatAsync(hosted.Client, first[0], "finished")).Status.ShouldBe(HttpStatusCode.OK);
        var second = await ClaimTogetherAsync(hosted.Client, workers.Take(20));
        second.Count.ShouldBe(1);
        (await LiveLeasesAsync(hosted)).ShouldBe(2);

        // A lost lease keeps its slot until it is ended after its expiry, and then frees it.
        await HostedChain.ExpireLeaseAsync(hosted, first[1].LeaseId);
        HostedChain.HeldOf(await HostedChain.ClaimAsync(hosted.Client, workers[20])).ShouldBeNull();
        await JobLeaseWorld.OrgSweepHandler(hosted.World.Api.Services)
            .HandleAsync(new("slot-test"), hosted.Org, Token);
        (await ClaimTogetherAsync(hosted.Client, workers.Skip(20))).Count.ShouldBe(1);
        (await LiveLeasesAsync(hosted)).ShouldBe(2);
    }

    [Fact]
    public async Task Claim_WhoseAdviceIsStale_IsRefusedByTheCountUnderTheLock()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database);
        var queued = await QueueAsync(hosted, 3);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        await using var holder = await fixture.OpenSuperuserAsync(database);
        await using (var lockSlots = holder.CreateCommand())
        {
            lockSlots.CommandText = $"select pg_advisory_lock(7425, hashtext('{hosted.Org:D}'))";
            await lockSlots.ExecuteNonQueryAsync(Token);
        }

        var claim = HostedChain.ClaimAsync(hosted.Client, worker);
        await HostedSwitch.WaitForWaiterAsync(hosted, switchLock: false, claim);
        // Two other jobs of the organization start after the claim read its candidates.
        await hosted.Fixture.ExecuteAsync(
            database,
            "begin; set local session_replication_role = replica; "
            + $"update public.job set state = 'leased' where id in ('{queued[1].JobId:D}', '{queued[2].JobId:D}'); commit;");
        await using (var unlock = holder.CreateCommand())
        {
            unlock.CommandText = "select pg_advisory_unlock_all()";
            await unlock.ExecuteNonQueryAsync(Token);
        }

        HostedChain.HeldOf(await claim).ShouldBeNull();
        (await LiveLeasesAsync(hosted)).ShouldBe(0);
    }

    [Fact]
    public async Task Claim_RetriedWhileTheFirstRequestWaits_AnswersTheSameLeaseAtTheLimit()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database, limit: 1);
        await QueueAsync(hosted, 2);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        await using var holder = await fixture.OpenSuperuserAsync(database);
        await using (var lockSlots = holder.CreateCommand())
        {
            lockSlots.CommandText = $"select pg_advisory_lock(7425, hashtext('{hosted.Org:D}'))";
            await lockSlots.ExecuteNonQueryAsync(Token);
        }

        var key = Guid.CreateVersion7().ToString();
        var first = HostedChain.ClaimAsync(hosted.Client, worker, key);
        var retry = HostedChain.ClaimAsync(hosted.Client, worker, key);
        await HostedSwitch.WaitForWaiterAsync(hosted, switchLock: false, Task.WhenAny(first, retry), waiters: 2);
        await using (var unlock = holder.CreateCommand())
        {
            unlock.CommandText = "select pg_advisory_unlock_all()";
            await unlock.ExecuteNonQueryAsync(Token);
        }

        var held = HostedChain.HeldOf(await first).ShouldNotBeNull();
        HostedChain.HeldOf(await retry).ShouldNotBeNull().LeaseId.ShouldBe(held.LeaseId);
        (await LiveLeasesAsync(hosted)).ShouldBe(1);
    }

    [Fact]
    public async Task Claim_WhenOrganizationsHoldNothing_ServesTheOneServedLongestAgoBeforeTheOldestJob()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var served = await StartAsync(database);
        await using var fresh = await StartAsync(database);
        var workers = await AddWorkersAsync(served, 2);
        await QueueAsync(served, 1);
        var done = await HostedChain.ClaimJobAsync(served.Client, workers[0]);
        (await HostedChain.HeartbeatAsync(served.Client, done, "finished")).Status.ShouldBe(HttpStatusCode.OK);

        // The served organization's next job is the older one; the other organization was never served.
        await QueueAsync(served, 1);
        await QueueAsync(fresh, 1);

        (await HostedChain.ClaimJobAsync(served.Client, workers[1])).ProjectId.ShouldBe(fresh.Project);
    }

    [Fact]
    public async Task Claim_AfterTenThousandJobsOfOneOrganization_ServesAnotherOrganizationNext()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        // A limit neither organization reaches: the turn order alone decides.
        await using var busy = await StartAsync(database, limit: 10);
        await using var other = await StartAsync(database, limit: 10);
        var queued = await QueueAsync(busy, 2);
        // The copies have no shard of their own, so they queue behind the two real jobs and are never reached.
        await fixture.ExecuteAsync(
            database,
            HostedClaimLoadTests.CopyJob(
                queued[1].JobId,
                copies: 10_000,
                shardBase: 1000,
                executor: "j.executor",
                pool: "null",
                createdAt: "j.created_at + n * interval '1 microsecond'"));
        var workers = await AddWorkersAsync(busy, 4);
        var held = await HostedChain.ClaimJobAsync(busy.Client, workers[0]);
        held.JobId.ShouldBe(queued[0].JobId);

        var waiting = (await QueueAsync(other, 1))[0];
        var next = await HostedChain.ClaimJobAsync(busy.Client, workers[1]);

        next.JobId.ShouldBe(waiting.JobId);

        // Both idle again: the organization whose last job started longest ago goes first.
        (await HostedChain.HeartbeatAsync(busy.Client, held, "finished")).Status.ShouldBe(HttpStatusCode.OK);
        (await HostedChain.HeartbeatAsync(busy.Client, next, "finished")).Status.ShouldBe(HttpStatusCode.OK);
        await QueueAsync(other, 1);
        (await HostedChain.ClaimJobAsync(busy.Client, workers[2])).ProjectId.ShouldBe(busy.Project);
    }

    [Theory]
    [InlineData("000011112222")]
    [InlineData("210012201120")]
    public async Task Claim_ThreeOrganizationsAndSixSlots_GivesEachTwo(string queueOrder)
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var zero = await StartAsync(database, limit: 10);
        await using var one = await StartAsync(database, limit: 10);
        await using var two = await StartAsync(database, limit: 10);
        HostedRunWorld[] organizations = [zero, one, two];
        foreach (var organization in queueOrder)
        {
            await QueueAsync(organizations[organization - '0'], 1);
        }

        var projects = new List<Guid>();
        foreach (var worker in await AddWorkersAsync(zero, 6))
        {
            projects.Add((await HostedChain.ClaimJobAsync(zero.Client, worker)).ProjectId);
        }

        foreach (var organization in organizations)
        {
            projects.Count(project => project == organization.Project).ShouldBe(2);
        }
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

    private static async Task<List<HeldHostedJob>> ClaimTogetherAsync(
        HttpClient client, IEnumerable<HostedWorkerCredential> workers)
    {
        var answers = await Task.WhenAll(workers.Select(worker => HostedChain.ClaimAsync(client, worker)).ToArray());
        return [.. answers.Select(HostedChain.HeldOf).OfType<HeldHostedJob>()];
    }

    private static Task<long> LiveLeasesAsync(HostedRunWorld hosted) =>
        hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            $"select count(*) from public.job_lease where org_id = '{hosted.Org:D}' and outcome = 'active'");
}
