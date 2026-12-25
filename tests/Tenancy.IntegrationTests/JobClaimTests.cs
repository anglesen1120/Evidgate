using System.Net;
using System.Text.Json;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The claim route through the real host and a real PostgreSQL: what a claim answers, which job it picks, who may
/// get it, how a lease ends and how a job that can no longer run leaves the queue.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class JobClaimTests(PostgresTenancyFixture fixture, TenancyHostPool hosts, ITestOutputHelper output)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly TenancyHostPool _hosts = hosts;

    private readonly ITestOutputHelper _output = output;

    private Task<JobLeaseWorld> StartAsync(IReadOnlyDictionary<string, string?>? settings = null) =>
        JobLeaseWorld.StartAsync(_fixture, _hosts, settings);

    [Fact]
    public async Task Claim_QueuedJob_AnswersLeaseSpecAndDeadline()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);

        var held = Held(await world.ClaimAsync(agent));

        held.GetProperty("job_id").GetGuid().ShouldBe(job);
        held.GetProperty("epoch").GetInt32().ShouldBe(1);
        held.GetProperty("heartbeat_interval_seconds").GetInt32().ShouldBe(15);
        var lease = (await world.LeasesAsync(job)).ShouldHaveSingleItem();
        lease.Id.ShouldBe(held.GetProperty("lease_id").GetGuid());
        lease.IdentityId.ShouldBe(agent.IdentityId);
        lease.Outcome.ShouldBe("active");
        lease.Epoch.ShouldBe(1);
        // Both stamps come from the database clock, so the lease length does not depend on this machine's clock.
        Math.Abs((lease.ExpiresAt - lease.HeartbeatAt).TotalSeconds - 90).ShouldBeLessThan(1);
        (held.GetProperty("expires_at").GetDateTimeOffset().UtcDateTime - lease.ExpiresAt).Duration()
            .ShouldBeLessThan(TimeSpan.FromSeconds(1));
        (await world.JobAsync(job)).ShouldBe(new JobRow("leased", 1, 2));

        var spec = held.GetProperty("job_spec");
        spec.GetProperty("run_namespace").GetString().ShouldBe(JobSpec.NamespaceOf(run));
        var storedHash = await _fixture.ScalarAsync<string>(
            world.Database, $"select job_spec_hash from public.job where id = '{job:D}'");
        JobSpecCodec.Hash(JobSpecCodec.Canonicalize(spec.GetRawText())).ShouldBe(storedHash);
        (await AuditAsync(world, "job.claim", job)).ShouldBe(1);
    }

    [Fact]
    public async Task Claim_QueueOfThree_HandsOutOldestFirst()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        // Inserted out of order, so the answer cannot come from insertion order or from the id.
        var middle = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(200));
        var oldest = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(300));
        var newest = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(100));

        var first = JobId(await world.ClaimAsync(agent));
        var second = JobId(await world.ClaimAsync(agent));
        var third = JobId(await world.ClaimAsync(agent));

        new[] { first, second, third }.ShouldBe([oldest, middle, newest]);
        ShouldBeEmpty(await world.ClaimAsync(agent));
    }

    [Fact]
    public async Task Claim_SameKeyTwice_ReplaysTheSameLease_AndLeasesNoSecondJob()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var first = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(60));
        var second = await world.SeedJobAsync(pool);
        var key = Guid.NewGuid().ToString("N");

        var answered = await world.ClaimAsync(agent, key);
        var replayed = await world.ClaimAsync(agent, key);

        JobId(answered).ShouldBe(first);
        JobId(replayed).ShouldBe(first);
        Held(replayed).GetProperty("lease_id").GetGuid().ShouldBe(Held(answered).GetProperty("lease_id").GetGuid());
        (await world.LeasesAsync(first)).Count.ShouldBe(1);
        (await world.JobAsync(second)).State.ShouldBe("queued");
        (await AuditAsync(world, "job.claim", first)).ShouldBe(1);
    }

    [Fact]
    public async Task Claim_SameKeyFromAnotherIdentity_DoesNotReplayTheFirstLease()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var one = await world.SeedAgentAsync(pool);
        var other = await world.SeedAgentAsync(pool);
        var first = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(60));
        var second = await world.SeedJobAsync(pool);
        var key = Guid.NewGuid().ToString("N");

        var mine = await world.ClaimAsync(one, key);
        var theirs = await world.ClaimAsync(other, key);

        JobId(mine).ShouldBe(first);
        JobId(theirs).ShouldBe(second);
        Held(theirs).GetProperty("lease_id").GetGuid().ShouldNotBe(Held(mine).GetProperty("lease_id").GetGuid());
        (await world.LeasesAsync(first)).ShouldHaveSingleItem().IdentityId.ShouldBe(one.IdentityId);
        (await world.LeasesAsync(second)).ShouldHaveSingleItem().IdentityId.ShouldBe(other.IdentityId);
    }

    [Fact]
    public async Task Claim_EmptyPool_AnswersNullJob_AndWritesNoLease()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);

        ShouldBeEmpty(await world.ClaimAsync(agent));

        (await world.CountAsync($"select count(*) from public.job_lease where service_identity_id = '{agent.IdentityId:D}'"))
            .ShouldBe(0);
    }

    [Fact]
    public async Task Claim_DisabledPool_AnswersNullJob_AndKeepsTheJobQueued()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);
        await world.DisablePoolAsync(pool);

        ShouldBeEmpty(await world.ClaimAsync(agent));

        (await world.JobAsync(job)).ShouldBe(new JobRow("queued", 0, 1));
        (await world.LeasesAsync(job)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("canceled")]
    [InlineData("complete")]
    public async Task Claim_JobOfAClosedRun_IsNeverHandedOut_AndDoesNotBlockTheQueue(string runState)
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var closedRun = await world.SeedRunAsync();
        var closed = await world.SeedJobAsync(pool, runId: closedRun, age: TimeSpan.FromSeconds(300));
        var open = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(10));
        await SetRunStateAsync(world, closedRun, runState);

        JobId(await world.ClaimAsync(agent)).ShouldBe(open);
        ShouldBeEmpty(await world.ClaimAsync(agent));

        (await world.JobAsync(closed)).ShouldBe(new JobRow("queued", 0, 1));
        (await world.LeasesAsync(closed)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Claim_JobWithElapsedQueueTimeout_IsSkipped_AndTheNextLiveJobIsReturned()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var elapsed = await world.SeedJobAsync(
            pool, age: TimeSpan.FromSeconds(300), queueTimeout: TimeSpan.FromSeconds(-5));
        var live = await world.SeedJobAsync(
            pool, age: TimeSpan.FromSeconds(60), queueTimeout: TimeSpan.FromSeconds(300));

        Claimed(await world.ClaimAsync(agent)).Job.ShouldBe(live);
        ShouldBeEmpty(await world.ClaimAsync(agent));

        (await world.JobAsync(elapsed)).ShouldBe(new JobRow("queued", 0, 1));
        (await world.LeasesAsync(elapsed)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Claim_JobOfAnotherPoolOrOrganization_IsNeverHandedOut()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var sibling = await world.SeedPoolAsync();
        var foreign = await world.SeedPoolAsync(world.ForeignOrg);
        var agent = await world.SeedAgentAsync(pool);
        var ofSibling = await world.SeedJobAsync(sibling);
        var ofForeign = await world.SeedJobAsync(foreign);
        var mine = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(-30));

        JobId(await world.ClaimAsync(agent)).ShouldBe(mine);
        ShouldBeEmpty(await world.ClaimAsync(agent));

        (await world.JobAsync(ofSibling)).State.ShouldBe("queued");
        (await world.JobAsync(ofForeign)).State.ShouldBe("queued");
    }

    [Fact]
    public async Task Claim_WithoutIdempotencyKey_Answers400_AndLeasesNothing()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);

        var answer = await world.Client.SendAsync(
            HttpMethod.Post, "/v1/agents/jobs/claim", JobLeaseWorld.As(agent), body: null, idempotencyKey: null);

        answer.Status.ShouldBe(HttpStatusCode.BadRequest, answer.Body.GetRawText());
        (await world.JobAsync(job)).State.ShouldBe("queued");
        (await world.LeasesAsync(job)).ShouldBeEmpty();
    }

    private static JsonElement Held(ApiAnswer answer)
    {
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body.GetRawText());
        var job = answer.Body.GetProperty("job");
        job.ValueKind.ShouldBe(JsonValueKind.Object, answer.Body.GetRawText());

        return job;
    }

    private static Guid JobId(ApiAnswer answer) => Held(answer).GetProperty("job_id").GetGuid();

    private static void ShouldBeEmpty(ApiAnswer answer)
    {
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body.GetRawText());
        answer.Body.GetProperty("job").ValueKind.ShouldBe(JsonValueKind.Null, answer.Body.GetRawText());
    }

    private static Task<long> AuditAsync(JobLeaseWorld world, string action, Guid job) =>
        world.CountAsync(
            $"""
             select count(*) from public.audit_log
              where org_id = '{world.Org:D}' and action = '{action}' and object_id = '{job:D}'
             """);

    /// <summary>Closes or cancels a run by owner SQL with triggers skipped: only the run's state matters to a claim.</summary>
    private static Task SetRunStateAsync(JobLeaseWorld world, Guid run, string state) =>
        world.ExecuteAsync(
            "begin; set local session_replication_role = replica; "
            + $"update public.run set state = '{state}' where id = '{run:D}'; commit;");
}
