using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>A lease that ends: re-claims, the lease budget, a job that may no longer run, and the audit rows.</summary>
public sealed partial class JobClaimTests
{
    [Fact]
    public async Task Claim_ExpiredLease_ReclaimedWithNextEpoch_OldLeaseEnded()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);
        var one = Claimed(await world.ClaimAsync(first));
        await world.SetLeaseEndAsync(one.Lease, TimeSpan.FromSeconds(-5));

        var two = Claimed(await world.ClaimAsync(second));

        two.Job.ShouldBe(job);
        two.Epoch.ShouldBe(2);
        two.Lease.ShouldNotBe(one.Lease);
        var leases = await world.LeasesAsync(job);
        leases.Count.ShouldBe(2);
        leases[0].Id.ShouldBe(one.Lease);
        leases[0].Outcome.ShouldBe("expired");
        leases[1].Id.ShouldBe(two.Lease);
        leases[1].IdentityId.ShouldBe(second.IdentityId);
        leases[1].Outcome.ShouldBe("active");
        (await world.JobAsync(job)).State.ShouldBe("leased");
        (await world.JobAsync(job)).Epoch.ShouldBe(2);
        (await AuditAsync(world, "job.claim", job)).ShouldBe(2);
        (await AuditAsync(world, "job.lease_expire", job)).ShouldBe(1);
        (await AuditAsync(world, "job.lose", job)).ShouldBe(0);
        // The expiry row is written by the second agent's claim, so it has to name the first as the holder.
        (await world.CountAsync(
            $"""
             select count(*) from public.audit_log
              where org_id = '{world.Org:D}' and action = 'job.lease_expire' and object_id = '{job:D}'
                and metadata->>'epoch' = '1' and metadata->>'holder_id' = '{first.IdentityId:D}'
             """)).ShouldBe(1);
        (await world.CountAsync(
            $"""
             select count(distinct metadata->>'epoch') from public.audit_log
              where org_id = '{world.Org:D}' and action = 'job.claim' and object_id = '{job:D}'
                and metadata->>'epoch' in ('1', '2')
             """)).ShouldBe(2);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("running")]
    [InlineData("finished")]
    public async Task Heartbeat_AfterAnotherAgentReclaimed_Answers409StaleLease_AndChangesNothing(string? status)
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);
        var one = Claimed(await world.ClaimAsync(first));
        await world.SetLeaseEndAsync(one.Lease, TimeSpan.FromSeconds(-5));
        var two = Claimed(await world.ClaimAsync(second));

        var before = await SnapshotAsync(world, job);
        var answer = await world.HeartbeatAsync(first, job, one.Lease, one.Epoch, status);

        answer.Status.ShouldBe(HttpStatusCode.Conflict, answer.Body.GetRawText());
        answer.ErrorCode.ShouldBe("stale_lease");
        var after = await SnapshotAsync(world, job);
        after.Job.ShouldBe(before.Job);
        after.Leases.ShouldBe(before.Leases);
        after.Job.State.ShouldBe("leased");
        after.Job.Epoch.ShouldBe(2);
        after.Leases.Single(lease => lease.Id == two.Lease).Version.ShouldBe(1);
    }

    [Fact]
    public async Task Heartbeat_OnAnExpiredLeaseNobodyReclaimed_Answers409StaleLease_AndChangesNothing()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);
        var held = Claimed(await world.ClaimAsync(agent));
        await world.SetLeaseEndAsync(held.Lease, TimeSpan.FromSeconds(-5));

        var before = await SnapshotAsync(world, job);
        var answer = await world.HeartbeatAsync(agent, job, held.Lease, held.Epoch, "running");

        answer.Status.ShouldBe(HttpStatusCode.Conflict, answer.Body.GetRawText());
        answer.ErrorCode.ShouldBe("stale_lease");
        var after = await SnapshotAsync(world, job);
        after.Job.ShouldBe(before.Job);
        after.Leases.ShouldBe(before.Leases);
    }

    [Fact]
    public async Task Heartbeat_OnALiveLease_ExtendsItAndReportsRunning()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);
        var held = Claimed(await world.ClaimAsync(agent));

        var answer = await world.HeartbeatAsync(agent, job, held.Lease, held.Epoch, "running");

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body.GetRawText());
        answer.Body.GetProperty("state").GetString().ShouldBe("running");
        (await world.JobAsync(job)).State.ShouldBe("running");
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("active");
    }

    [Fact]
    public async Task Claim_TwelveExpiredJobs_FirstClaimFreesTen_AndTheNextTakesTheRest()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        for (var i = 0; i < 12; i++)
        {
            await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(60 - i));
        }

        var held = new List<ClaimedJob>();
        for (var i = 0; i < 12; i++)
        {
            held.Add(Claimed(await world.ClaimAsync(first)));
        }

        foreach (var lease in held)
        {
            await world.SetLeaseEndAsync(lease.Lease, TimeSpan.FromSeconds(-5));
        }

        var one = Claimed(await world.ClaimAsync(second));

        held.Select(lease => lease.Job).ShouldContain(one.Job);
        one.Epoch.ShouldBe(2);
        await AssertExpiryCountsAsync(world, pool, first, expired: 10, queued: 9, leased: 3);

        var two = Claimed(await world.ClaimAsync(second));

        held.Select(lease => lease.Job).ShouldContain(two.Job);
        two.Job.ShouldNotBe(one.Job);
        await AssertExpiryCountsAsync(world, pool, first, expired: 12, queued: 10, leased: 2);
        (await AuditAsync(world, "job.lease_expire", one.Job)).ShouldBe(1);
    }

    [Fact]
    public async Task Claim_WithALiveLeaseOfThePool_DoesNotFreeIt()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);
        var held = Claimed(await world.ClaimAsync(first));

        ShouldBeEmpty(await world.ClaimAsync(second));

        (await world.JobAsync(job)).ShouldBe(new JobRow("leased", 1, 2));
        var lease = (await world.LeasesAsync(job)).ShouldHaveSingleItem();
        lease.Id.ShouldBe(held.Lease);
        lease.Outcome.ShouldBe("active");
        (await AuditAsync(world, "job.lease_expire", job)).ShouldBe(0);
    }

    [Fact]
    public async Task Claim_SideEffectingJobWhoseLeaseExpired_EndsLost_AndIsNeverHandedOutAgain()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool, sideEffecting: true);
        var held = Claimed(await world.ClaimAsync(first));
        await world.SetLeaseEndAsync(held.Lease, TimeSpan.FromSeconds(-5));

        ShouldBeEmpty(await world.ClaimAsync(second));
        ShouldBeEmpty(await world.ClaimAsync(first));

        (await world.JobAsync(job)).State.ShouldBe("lost");
        (await world.JobAsync(job)).Epoch.ShouldBe(1);
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("expired");
        (await AuditAsync(world, "job.lose", job)).ShouldBe(1);
        (await AuditAsync(world, "job.lease_expire", job)).ShouldBe(0);
        (await world.CountAsync(
            $"""
             select count(*) from public.audit_log
              where org_id = '{world.Org:D}' and action = 'job.lose' and object_id = '{job:D}'
                and metadata->>'epoch' = '1' and metadata->>'holder_id' = '{first.IdentityId:D}'
             """)).ShouldBe(1);
    }

    [Fact]
    public async Task Claim_JobWhoseFifthLeaseExpired_EndsLost_NeverHandedOutAgain()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);
        for (var epoch = 1; epoch <= 5; epoch++)
        {
            var held = Claimed(await world.ClaimAsync(epoch % 2 == 1 ? first : second));
            held.Job.ShouldBe(job);
            held.Epoch.ShouldBe(epoch);
            await world.SetLeaseEndAsync(held.Lease, TimeSpan.FromSeconds(-5));
        }

        ShouldBeEmpty(await world.ClaimAsync(first));

        var lost = await world.JobAsync(job);

        lost.State.ShouldBe("lost");
        lost.Epoch.ShouldBe(5);
        ShouldBeEmpty(await world.ClaimAsync(second));
        (await world.JobAsync(job)).ShouldBe(lost);
        var leases = await world.LeasesAsync(job);
        leases.Count.ShouldBe(5);
        leases.Select(lease => lease.Outcome).ShouldAllBe(outcome => outcome == "expired");
        (await AuditAsync(world, "job.lose", job)).ShouldBe(1);
        (await AuditAsync(world, "job.lease_expire", job)).ShouldBe(4);
    }

    [Fact]
    public async Task Claim_HonoursTheConfiguredMaxLeases_SoAJobEndsLostSooner()
    {
        await using var world = await StartAsync(new Dictionary<string, string?>
        {
            ["EVIDGATE:Jobs:Lease:MaxLeases"] = "2",
        });
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);
        for (var epoch = 1; epoch <= 2; epoch++)
        {
            var held = Claimed(await world.ClaimAsync(first));
            held.Job.ShouldBe(job);
            held.Epoch.ShouldBe(epoch);
            await world.SetLeaseEndAsync(held.Lease, TimeSpan.FromSeconds(-5));
        }

        ShouldBeEmpty(await world.ClaimAsync(second));

        (await world.JobAsync(job)).State.ShouldBe("lost");
        (await world.LeasesAsync(job)).Count.ShouldBe(2);
        (await AuditAsync(world, "job.lose", job)).ShouldBe(1);
    }

    [Fact]
    public async Task Claim_ExpiredRunningLease_IsReclaimedWithNextEpoch_AndTheOldHolderIsStaled()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);
        var one = Claimed(await world.ClaimAsync(first));
        var running = await world.HeartbeatAsync(first, job, one.Lease, one.Epoch, "running");
        running.Status.ShouldBe(HttpStatusCode.OK, running.Body.GetRawText());
        (await world.JobAsync(job)).State.ShouldBe("running");
        await world.SetLeaseEndAsync(one.Lease, TimeSpan.FromSeconds(-5));

        var two = Claimed(await world.ClaimAsync(second));

        two.Job.ShouldBe(job);
        two.Epoch.ShouldBe(2);
        var leases = await world.LeasesAsync(job);
        leases.Count.ShouldBe(2);
        leases[0].Id.ShouldBe(one.Lease);
        leases[0].Outcome.ShouldBe("expired");
        leases[1].Id.ShouldBe(two.Lease);
        leases[1].Outcome.ShouldBe("active");
        var reclaimed = await world.JobAsync(job);
        reclaimed.State.ShouldBe("leased");
        reclaimed.Epoch.ShouldBe(2);

        var before = (await world.JobAsync(job), await world.LeasesAsync(job));
        var beat = await world.HeartbeatAsync(first, job, one.Lease, one.Epoch);
        beat.Status.ShouldBe(HttpStatusCode.Conflict, beat.Body.GetRawText());
        beat.ErrorCode.ShouldBe("stale_lease");
        var stale = await world.HeartbeatAsync(first, job, one.Lease, one.Epoch, "finished");

        stale.Status.ShouldBe(HttpStatusCode.Conflict, stale.Body.GetRawText());
        stale.ErrorCode.ShouldBe("stale_lease");
        (await world.JobAsync(job)).ShouldBe(before.Item1);
        (await world.LeasesAsync(job)).ShouldBe(before.Item2);
    }

    [Fact]
    public async Task Claim_ElevenExpiredSideEffectingJobs_FirstClaimLosesTen_AndTheSecondLosesTheRest()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var held = new List<ClaimedJob>();
        for (var i = 0; i < 11; i++)
        {
            await world.SeedJobAsync(pool, sideEffecting: true, age: TimeSpan.FromSeconds(60 - i));
        }

        for (var i = 0; i < 11; i++)
        {
            held.Add(Claimed(await world.ClaimAsync(first)));
        }

        foreach (var lease in held)
        {
            await world.SetLeaseEndAsync(lease.Lease, TimeSpan.FromSeconds(-5));
        }

        ShouldBeEmpty(await world.ClaimAsync(second));
        await AssertExpiryCountsAsync(world, pool, first, expired: 10, queued: 0, leased: 1);

        ShouldBeEmpty(await world.ClaimAsync(second));
        await AssertExpiryCountsAsync(world, pool, first, expired: 11, queued: 0, leased: 0);
        (await world.CountAsync(
            $"select count(*) from public.job where org_id = '{world.Org:D}' and pool_id = '{pool:D}' and state = 'lost'"))
            .ShouldBe(11);
    }

    private static ClaimedJob Claimed(ApiAnswer answer)
    {
        var job = Held(answer);
        return new ClaimedJob(
            job.GetProperty("job_id").GetGuid(),
            job.GetProperty("lease_id").GetGuid(),
            job.GetProperty("epoch").GetInt32());
    }

    private static async Task<ClaimSnapshot> SnapshotAsync(JobLeaseWorld world, Guid job) =>
        new(await world.JobAsync(job), [.. await world.LeasesAsync(job)]);

    private static async Task AssertExpiryCountsAsync(
        JobLeaseWorld world, Guid pool, LeaseAgent first, int expired, int queued, int leased)
    {
        (await world.CountAsync(
            $"""
             select count(*) from public.job j
               join public.job_lease l on l.org_id = j.org_id and l.job_id = j.id
              where j.org_id = '{world.Org:D}' and j.pool_id = '{pool:D}'
                and l.service_identity_id = '{first.IdentityId:D}' and l.outcome = 'expired'
             """)).ShouldBe(expired);
        (await world.CountAsync(
            $"select count(*) from public.job where org_id = '{world.Org:D}' and pool_id = '{pool:D}' and state = 'queued'"))
            .ShouldBe(queued);
        (await world.CountAsync(
            $"select count(*) from public.job where org_id = '{world.Org:D}' and pool_id = '{pool:D}' and state = 'leased'"))
            .ShouldBe(leased);
    }

    private sealed record ClaimedJob(Guid Job, Guid Lease, int Epoch);

    private sealed record ClaimSnapshot(JobRow Job, List<LeaseRow> Leases);
}
