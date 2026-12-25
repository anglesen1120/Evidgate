using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The agent's heartbeat through the real host: a live lease is extended, the job moves as the agent reports and
/// never past its execution deadline, while a finished report leaves the run alone.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class JobHeartbeatTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;
    private readonly TenancyHostPool _hosts = hosts;

    private Task<JobLeaseWorld> StartAsync() => JobLeaseWorld.StartAsync(_fixture, _hosts);

    [Fact]
    public async Task Heartbeat_LiveLease_ExtendsExpiryAndMovesHeartbeatAt()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        var before = (await world.LeasesAsync(held.JobId)).Single();

        var answer = await world.BeatAsync(held);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("job_id").GetGuid().ShouldBe(held.JobId);
        answer.Body.GetProperty("lease_id").GetGuid().ShouldBe(held.LeaseId);
        answer.Body.GetProperty("epoch").GetInt32().ShouldBe(held.Epoch);
        answer.Body.GetProperty("state").GetString().ShouldBe("leased");
        answer.Body.GetProperty("expires_at").GetDateTimeOffset().ShouldBeGreaterThan(held.ExpiresAt);

        var after = (await world.LeasesAsync(held.JobId)).Single();
        after.Outcome.ShouldBe("active");
        after.HeartbeatAt.ShouldBeGreaterThan(before.HeartbeatAt);
        after.ExpiresAt.ShouldBeGreaterThan(before.ExpiresAt);
    }

    [Fact]
    public async Task Heartbeat_Running_MovesLeasedJobToRunning()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();

        var answer = await world.BeatAsync(held, "running");

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("state").GetString().ShouldBe("running");
        (await world.JobAsync(held.JobId)).State.ShouldBe("running");
        (await world.LeasesAsync(held.JobId)).Single().Outcome.ShouldBe("active");
    }

    [Fact]
    public async Task Heartbeat_Finished_MovesJobAndLeaseAndLeavesRunUnchanged()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        var stateBefore = await world.RunStateAsync(held.Run);
        var versionBefore = await world.RunVersionAsync(held.Run);

        var answer = await world.BeatAsync(held, "finished");

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("state").GetString().ShouldBe("finished");
        (await world.JobAsync(held.JobId)).State.ShouldBe("finished");
        (await world.LeasesAsync(held.JobId)).Single().Outcome.ShouldBe("completed");
        (await world.RunStateAsync(held.Run)).ShouldBe(stateBefore);
        (await world.RunVersionAsync(held.Run)).ShouldBe(versionBefore);
    }

    [Fact]
    public async Task Heartbeat_FinishedRepeatedWithSameLease_200ChangesNothing()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        (await world.BeatAsync(held, "finished")).Status.ShouldBe(HttpStatusCode.OK);
        var afterFirst = await world.SnapshotAsync(held.JobId);

        var repeat = await world.BeatAsync(held, "finished");

        repeat.Status.ShouldBe(HttpStatusCode.OK, repeat.ErrorMessage);
        repeat.Body.GetProperty("state").GetString().ShouldBe("finished");
        repeat.Body.GetProperty("expires_at").GetDateTimeOffset().ShouldBe(held.ExpiresAt);
        (await world.SnapshotAsync(held.JobId)).ShouldBeUnchangedFrom(afterFirst);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Heartbeat_AfterFinished_409JobFinished(bool withStatus)
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        (await world.BeatAsync(held, "finished")).Status.ShouldBe(HttpStatusCode.OK);
        var before = await world.SnapshotAsync(held.JobId);

        var answer = await world.BeatAsync(held, withStatus ? "running" : null);

        answer.Status.ShouldBe(HttpStatusCode.Conflict, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("job_finished");
        (await world.SnapshotAsync(held.JobId)).ShouldBeUnchangedFrom(before);
    }

    [Fact]
    public async Task Heartbeat_LeaseEndingOneSecondAhead_StillExtends()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        await world.SetLeaseEndAsync(held.LeaseId, TimeSpan.FromSeconds(1));
        var before = (await world.LeasesAsync(held.JobId)).Single();

        var answer = await world.BeatAsync(held);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var after = (await world.LeasesAsync(held.JobId)).Single();
        after.Outcome.ShouldBe("active");
        after.ExpiresAt.ShouldBeGreaterThan(before.ExpiresAt);
        (after.ExpiresAt - after.HeartbeatAt).ShouldBe(TimeSpan.FromSeconds(90));
        answer.Body.GetProperty("expires_at").GetDateTimeOffset().UtcDateTime.ShouldBeGreaterThan(before.ExpiresAt);
    }

    [Fact]
    public async Task Heartbeat_LeaseEndedOneSecondAgo_409StaleLeaseAndRowsUnchanged()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        await world.SetLeaseEndAsync(held.LeaseId, TimeSpan.FromSeconds(-1));
        var before = await world.SnapshotAsync(held.JobId);
        before.Job.State.ShouldBe("leased");
        before.Leases.Single().Outcome.ShouldBe("active");

        var answer = await world.BeatAsync(held);

        answer.Status.ShouldBe(HttpStatusCode.Conflict, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("stale_lease");
        (await world.SnapshotAsync(held.JobId)).ShouldBeUnchangedFrom(before);
    }

    [Fact]
    public async Task Heartbeat_ShortExecutionTimeout_NeverExtendsPastTheJobDeadline()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var spec = JobSpecSamples.Valid(run, world.Specs.SuiteRevision, world.Specs.EnvironmentRevision)
        with
        { ExecutionTimeoutS = 20 };
        var written = await world.Specs.WriteAsync(run, spec);
        written.IsSuccess.ShouldBeTrue(written.Error?.Message);
        var jobId = await world.SeedJobAsync(pool, runId: run, specHash: written.Value);
        var held = await world.ClaimNextAsync(agent, run, jobId);

        var answer = await world.BeatAsync(held);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("expires_at").GetDateTimeOffset().ShouldBe(held.ExpiresAt);
        (await world.LeasesAsync(jobId)).Single().ExpiresAt.ShouldBe(held.ExpiresAt.UtcDateTime);
        (await world.CountAsync(
            $"""
             select count(*) from public.job_lease l
               join public.job j on j.org_id = l.org_id and j.id = l.job_id
              where l.id = '{held.LeaseId:D}' and l.expires_at = j.execution_timeout_at
             """)).ShouldBe(1, "the heartbeat stops at the job's execution deadline");
    }

    [Fact]
    public async Task Heartbeat_Extensions_AddNoAuditRowAndFinishWritesOne()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        var claimed = await world.AuditAsync("job.claim", held.JobId);
        claimed.ShouldBe(1);

        (await world.BeatAsync(held, "running")).Status.ShouldBe(HttpStatusCode.OK);
        (await world.BeatAsync(held)).Status.ShouldBe(HttpStatusCode.OK);

        (await world.AuditAsync("job.finish", held.JobId)).ShouldBe(0);
        (await world.SnapshotAsync(held.JobId)).AuditRows.ShouldBe(claimed, "an extension writes no audit row");

        (await world.BeatAsync(held, "finished")).Status.ShouldBe(HttpStatusCode.OK);
        (await world.BeatAsync(held, "finished")).Status.ShouldBe(HttpStatusCode.OK);
        (await world.AuditAsync("job.finish", held.JobId)).ShouldBe(1);
        (await world.CountAsync(
            $"""
             select count(*) from public.audit_log
              where action = 'job.finish' and object_id = '{held.JobId:D}' and metadata->>'epoch' = '{held.Epoch}'
             """)).ShouldBe(1);
    }
}
