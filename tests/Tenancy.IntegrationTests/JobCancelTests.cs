using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Run cancellation through the real member route: every open job of the run is canceled with its lease
/// released, finished and other-run jobs are left alone, and a heartbeat after the cancel is refused.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class JobCancelTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;
    private readonly TenancyHostPool _hosts = hosts;

    private Task<JobLeaseWorld> StartAsync() => JobLeaseWorld.StartAsync(_fixture, _hosts);

    private sealed record CancelSetup(
        Guid Run,
        HeldJob Leased,
        HeldJob Running,
        HeldJob Finished,
        Guid Queued,
        Guid OtherJob);

    private static async Task<CancelSetup> ArrangeAsync(JobLeaseWorld world)
    {
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var otherRun = await world.SeedRunAsync();

        var leased = await world.HoldAsync(agent, run);
        var running = await world.HoldAsync(agent, run);
        (await world.BeatAsync(running, "running")).Status.ShouldBe(HttpStatusCode.OK);

        var finished = await world.HoldAsync(agent, run);
        (await world.BeatAsync(finished, "finished")).Status.ShouldBe(HttpStatusCode.OK);

        var queued = await world.SeedJobAsync(pool, runId: run);
        var otherJob = await world.SeedJobAsync(pool, runId: otherRun);
        return new CancelSetup(run, leased, running, finished, queued, otherJob);
    }

    [Fact]
    public async Task CancelRun_OpenJobsCanceledAndLeasesReleased_FinishedAndOtherRunUntouched()
    {
        await using var world = await StartAsync();
        var setup = await ArrangeAsync(world);
        var finishedBefore = await world.SnapshotAsync(setup.Finished.JobId);
        var otherBefore = await world.SnapshotAsync(setup.OtherJob);

        var answer = await world.CancelRunAsync(setup.Run);

        answer.Status.ShouldBe(HttpStatusCode.Accepted, answer.ErrorMessage);
        (await world.RunStateAsync(setup.Run)).ShouldBe("canceled");
        (await world.JobAsync(setup.Leased.JobId)).State.ShouldBe("canceled");
        (await world.JobAsync(setup.Running.JobId)).State.ShouldBe("canceled");
        (await world.JobAsync(setup.Queued)).State.ShouldBe("canceled");
        (await world.JobAsync(setup.Finished.JobId)).State.ShouldBe("finished");
        (await world.JobAsync(setup.OtherJob)).State.ShouldBe("queued");

        (await world.LeasesAsync(setup.Leased.JobId)).Single().Outcome.ShouldBe("released");
        (await world.LeasesAsync(setup.Running.JobId)).Single().Outcome.ShouldBe("released");
        (await world.LeasesAsync(setup.Queued)).ShouldBeEmpty();

        (await world.AuditAsync("job.cancel", setup.Leased.JobId)).ShouldBe(1);
        (await world.AuditAsync("job.cancel", setup.Running.JobId)).ShouldBe(1);
        (await world.AuditAsync("job.cancel", setup.Queued)).ShouldBe(1);
        (await world.AuditAsync("job.cancel", setup.Finished.JobId)).ShouldBe(0);
        (await world.AuditAsync("job.cancel", setup.OtherJob)).ShouldBe(0);

        (await world.SnapshotAsync(setup.Finished.JobId)).ShouldBeUnchangedFrom(finishedBefore);
        (await world.SnapshotAsync(setup.OtherJob)).ShouldBeUnchangedFrom(otherBefore);
        await world.ShouldHaveNothingOpenAsync(setup.Run);
    }

    [Fact]
    public async Task CancelRun_HeartbeatAfterCancel_409JobFinishedAndCanceledJobsNeverClaimed()
    {
        await using var world = await StartAsync();
        var setup = await ArrangeAsync(world);
        (await world.CancelRunAsync(setup.Run)).Status.ShouldBe(HttpStatusCode.Accepted);

        var leasedBefore = await world.SnapshotAsync(setup.Leased.JobId);
        var leasedBeat = await world.BeatAsync(setup.Leased);
        leasedBeat.Status.ShouldBe(HttpStatusCode.Conflict, leasedBeat.ErrorMessage);
        leasedBeat.ErrorCode.ShouldBe("job_finished");
        (await world.SnapshotAsync(setup.Leased.JobId)).ShouldBeUnchangedFrom(leasedBefore);

        var runningBeat = await world.BeatAsync(setup.Running, "running");
        runningBeat.Status.ShouldBe(HttpStatusCode.Conflict, runningBeat.ErrorMessage);
        runningBeat.ErrorCode.ShouldBe("job_finished");

        var claim = await world.ClaimAsync(setup.Leased.Agent);
        claim.Status.ShouldBe(HttpStatusCode.OK, claim.ErrorMessage);
        var claimed = HeartbeatSteps.ClaimedJob(claim);
        claimed.HasValue.ShouldBeTrue("only the other run's queued job is left to hand out");
        claimed!.Value.GetProperty("job_id").GetGuid().ShouldBe(setup.OtherJob);
        (await world.JobAsync(setup.Queued)).State.ShouldBe("canceled");
    }
}
