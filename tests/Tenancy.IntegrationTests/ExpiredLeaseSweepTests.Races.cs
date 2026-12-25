using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>The expired-lease sweep beside a run cancel: the job ends canceled and its lease ends exactly once.</summary>
[Trait("Category", "Docker")]
public sealed partial class ExpiredLeaseSweepTests
{
    [Fact]
    public async Task Sweep_ConcurrentWithRunCancel_LeaseEndsOnceAndJobIsCanceled()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        await world.SeedJobAsync(pool, runId: run, age: TimeSpan.FromSeconds(30));
        var (job, lease, epoch) = await world.ClaimAndMoveEndAsync(agent, TimeSpan.FromSeconds(-5));
        var admin = TenancyApiFactory.Resolved(user: world.Admin, orgHeader: world.Org);
        var cancel = world.Client.SendAsync(
            HttpMethod.Post, $"/v1/runs/{run:D}/cancel", admin, new { reason = "race" }, NewKey());
        var sweep = world.OrgSweepHandler().SweepOrganizationAsync(world.Org, Token);
        await Task.WhenAll(cancel, sweep);
        var cancelled = await cancel;
        cancelled.Status.ShouldBe(HttpStatusCode.Accepted, cancelled.ErrorMessage);

        var after = await world.JobAsync(job);
        after.State.ShouldBe("canceled");
        after.Epoch.ShouldBe(epoch);
        var leaseRow = (await world.LeasesAsync(job)).ShouldHaveSingleItem();
        leaseRow.Id.ShouldBe(lease);
        leaseRow.Outcome.ShouldBeOneOf("expired", "released");
        (await world.RunStateAsync(run)).ShouldBe("canceled");
        (await world.AuditCountAsync("job.cancel", job)).ShouldBe(1);
        var expired = leaseRow.Outcome == "expired" ? 1 : 0;
        (await world.AuditCountAsync("job.lease_expire", job)).ShouldBe(expired);
    }

    [Fact]
    public async Task Sweep_AfterRunCanceled_LeavesCanceledJobAndReleasedLease()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        await world.SeedJobAsync(pool, runId: run, age: TimeSpan.FromSeconds(30));
        var (job, _, epoch) = await world.ClaimAndMoveEndAsync(agent, TimeSpan.FromSeconds(90));
        var admin = TenancyApiFactory.Resolved(user: world.Admin, orgHeader: world.Org);
        var cancel = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/runs/{run:D}/cancel", admin, new { reason = "already" }, NewKey());
        cancel.Status.ShouldBe(HttpStatusCode.Accepted, cancel.ErrorMessage);
        (await world.JobAsync(job)).State.ShouldBe("canceled");
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("released");

        await world.SweepAsync();

        var after = await world.JobAsync(job);
        after.State.ShouldBe("canceled");
        after.Epoch.ShouldBe(epoch);
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("released");
        (await world.AuditCountAsync("job.cancel", job)).ShouldBe(1);
        (await world.AuditCountAsync("job.lease_expire", job)).ShouldBe(0);
    }
}
