using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Orchestrator.Application.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The expired-lease sweep over the real database: a lease no agent came back to is freed on a clock, the same rule
/// the claim's lazy path runs, one change per lease under races, per-org isolation, and open jobs of closed runs canceled.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class ExpiredLeaseSweepTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ExpiredLeaseSweepTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sweep_ExpiredLeaseInAPoolWithNoClaimTraffic_ReturnsTheJobToQueued_WithOneSystemAudit()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);
        var (claimed, _, epoch) = await world.ClaimAndMoveEndAsync(agent, TimeSpan.FromSeconds(-5));

        await world.SweepAsync();

        claimed.ShouldBe(job);
        var after = await world.JobAsync(job);
        after.State.ShouldBe("queued", "a free lease goes back to the queue on the sweep's clock");
        after.Epoch.ShouldBe(epoch, "the epoch only rises at a claim");
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("expired");
        (await world.AuditCountAsync("job.lease_expire", job)).ShouldBe(1);
        (await world.AuditCountAsync("job.lose", job)).ShouldBe(0);
        (await world.AuditActorAsync("job.lease_expire", job)).ShouldBe("system|system");
        (await world.CountAsync(
            $"""
             select count(*) from public.audit_log
              where org_id = '{world.Org:D}' and action = 'job.lease_expire' and object_id = '{job:D}'
                and metadata->>'epoch' = '{epoch}' and metadata->>'holder_id' = '{agent.IdentityId:D}'
                and metadata->>'source' = 'sweep'
             """)).ShouldBe(1, "the expiry row names the holder whose lease ended and the sweep as its source");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Sweep_LeaseExpiry_SideEffectingOrAtLeaseBudget_EndsLost(bool sideEffecting, bool atBudget)
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool, sideEffecting: sideEffecting);
        // Only a claim moves the epoch: the budget case takes over its own expired lease until the fifth one.
        var claims = atBudget ? 5 : 1;
        var epoch = 0;
        for (var i = 0; i < claims; i++)
        {
            (_, _, epoch) = await world.ClaimAndMoveEndAsync(agent, TimeSpan.FromSeconds(-5));
        }

        epoch.ShouldBe(claims);

        await world.SweepAsync();

        (await world.JobAsync(job)).State.ShouldBe("lost");
        (await world.JobAsync(job)).Epoch.ShouldBe(epoch);
        (await world.LeasesAsync(job)).Count.ShouldBe(claims);
        (await world.LeasesAsync(job)).ShouldAllBe(lease => lease.Outcome == "expired");
        (await world.AuditCountAsync("job.lose", job)).ShouldBe(1);
        // The claims that took over an expired lease wrote the earlier rows; the sweep wrote none of them.
        (await world.AuditCountAsync("job.lease_expire", job)).ShouldBe(claims - 1);
        (await world.AuditActorAsync("job.lose", job)).ShouldBe("system|system");
        (await world.CountAsync(
            $"""
             select count(*) from public.audit_log
              where org_id = '{world.Org:D}' and action = 'job.lose' and object_id = '{job:D}'
                and metadata->>'source' = 'sweep'
             """)).ShouldBe(1);
    }

    [Fact]
    public async Task Sweep_OneSecondBeforeLeaseEnd_ChangesNothing()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);
        await world.ClaimAndMoveEndAsync(agent, TimeSpan.FromSeconds(1));

        await world.SweepAsync();

        (await world.JobAsync(job)).State.ShouldBe("leased");
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("active");
        (await world.AuditCountAsync("job.lease_expire", job)).ShouldBe(0);
        (await world.AuditCountAsync("job.lose", job)).ShouldBe(0);
    }

    [Fact]
    public async Task Sweep_TwoConcurrentSweeps_EachLeaseChangesExactlyOnce()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var held = new List<(Guid Job, Guid Lease)>();
        for (var i = 0; i < 3; i++)
        {
            await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(30 - i));
        }

        // All ends move after the last claim: a claim takes over an expired lease before the next queued job.
        for (var i = 0; i < 3; i++)
        {
            var (job, lease, _) = await world.ClaimAndMoveEndAsync(agent, TimeSpan.FromMinutes(5));
            held.Add((job, lease));
        }

        var jobs = held.Select(row => row.Job).Distinct().ToList();
        jobs.Count.ShouldBe(3);
        foreach (var (_, lease) in held)
        {
            await world.SetLeaseEndAsync(lease, TimeSpan.FromSeconds(-5));
        }

        await Task.WhenAll(
            world.OrgSweepHandler().SweepOrganizationAsync(world.Org, Token),
            world.OrgSweepHandler().SweepOrganizationAsync(world.Org, Token));

        foreach (var job in jobs)
        {
            (await world.JobAsync(job)).State.ShouldBe("queued");
            (await world.JobAsync(job)).Epoch.ShouldBe(1);
            (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("expired");
            (await world.AuditCountAsync("job.lease_expire", job)).ShouldBe(1, "two sweeps free one lease once");
        }
    }

    [Fact]
    public async Task Sweep_ConcurrentWithAClaim_EachLeaseChangesExactlyOnce()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        for (var i = 0; i < 4; i++)
        {
            // A fresh pool per round: either side may leave the job where the next round's claim would pick it up.
            var pool = await world.SeedPoolAsync();
            var holder = await world.SeedAgentAsync(pool);
            var claimant = await world.SeedAgentAsync(pool);
            await world.SeedJobAsync(pool);
            var (job, lease, _) = await world.ClaimAndMoveEndAsync(holder, TimeSpan.FromSeconds(-5));
            var sweepTask = world.OrgSweepHandler().SweepOrganizationAsync(world.Org, Token);
            var claimTask = world.ClaimAsync(claimant);
            await sweepTask;
            await claimTask;

            var leases = await world.LeasesAsync(job);
            leases.First(row => row.Id == lease).Outcome.ShouldBe("expired");
            leases.Count(row => row.Outcome == "expired").ShouldBe(1, "a lease ends once");
            var after = await world.JobAsync(job);
            if (after.State == "leased")
            {
                after.Epoch.ShouldBe(2);
                leases.Count.ShouldBe(2);
                leases.Last().Outcome.ShouldBe("active");
            }
            else
            {
                after.State.ShouldBe("queued");
                after.Epoch.ShouldBe(1);
                leases.ShouldHaveSingleItem();
            }

            (await world.AuditCountAsync("job.lease_expire", job)).ShouldBe(1);
        }
    }

    [Fact]
    public async Task Sweep_ConcurrentWithAHeartbeat_LeaseChangesExactlyOnce_AndTheHeartbeatAnswers409()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        for (var i = 0; i < 4; i++)
        {
            var pool = await world.SeedPoolAsync();
            var agent = await world.SeedAgentAsync(pool);
            await world.SeedJobAsync(pool);
            var (job, lease, epoch) = await world.ClaimAndMoveEndAsync(agent, TimeSpan.FromSeconds(-5));
            var sweepTask = world.OrgSweepHandler().SweepOrganizationAsync(world.Org, Token);
            var beatTask = world.HeartbeatAsync(agent, job, lease, epoch, "running");
            var beat = await beatTask;
            await sweepTask;

            beat.Status.ShouldBe(HttpStatusCode.Conflict, beat.Body.GetRawText());
            beat.ErrorCode.ShouldBe("stale_lease");
            (await world.JobAsync(job)).State.ShouldBe("queued");
            (await world.JobAsync(job)).Epoch.ShouldBe(epoch);
            (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("expired");
            (await world.AuditCountAsync("job.lease_expire", job)).ShouldBe(1);
        }
    }

    [Fact]
    public async Task Sweep_FailingRowInOneOrg_DoesNotStopTheOrgOrTheOtherOrg()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var goodAgent = await world.SeedAgentAsync(pool);
        var badAgent = await world.SeedAgentAsync(pool);
        var good = await world.SeedJobAsync(pool);
        var (goodClaimed, goodLease, _) = await world.ClaimAndMoveEndAsync(goodAgent, TimeSpan.FromMinutes(5));
        goodClaimed.ShouldBe(good);
        var bad = await world.SeedJobAsync(pool);
        var (badClaimed, badLease, _) = await world.ClaimAndMoveEndAsync(badAgent, TimeSpan.FromMinutes(5));
        badClaimed.ShouldBe(bad);
        await world.SetLeaseEndAsync(goodLease, TimeSpan.FromSeconds(-5));
        await world.SetLeaseEndAsync(badLease, TimeSpan.FromSeconds(-5));

        var foreignPool = await world.SeedPoolAsync(world.ForeignOrg);
        var foreignAgent = await world.SeedAgentAsync(foreignPool);
        var foreign = await world.SeedJobAsync(foreignPool);
        var (foreignClaimed, foreignLease, _) = await world.ClaimAndMoveEndAsync(
            foreignAgent, TimeSpan.FromSeconds(-5));
        foreignClaimed.ShouldBe(foreign);

        var suffix = bad.ToString("N")[..12];
        var trigger = $"expired_sweep_poison_{suffix}";
        await world.ExecuteAsync(
            $"""
             create or replace function public.{trigger}() returns trigger language plpgsql as $$
             begin
               if old.id = '{bad:D}'::uuid then
                 raise exception 'poison job' using errcode = 'P0001';
               end if;
               return new;
             end $$;
             create trigger {trigger} before update on public.job for each row execute function public.{trigger}();
             """);
        try
        {
            var thrown = await Should.ThrowAsync<AggregateException>(async () => await world.SweepAsync());

            thrown.InnerExceptions.Count.ShouldBeGreaterThan(0);
            (await world.JobAsync(good)).State.ShouldBe("queued");
            (await world.JobAsync(foreign)).State.ShouldBe("queued");
            (await world.LeasesAsync(foreign)).Single(row => row.Id == foreignLease).Outcome.ShouldBe("expired");
            (await world.JobAsync(bad)).State.ShouldBe("leased");
            (await world.LeasesAsync(bad)).Single(row => row.Id == badLease).Outcome.ShouldBe("active");
            (await world.AuditCountAsync("job.lease_expire", bad)).ShouldBe(0);
            (await world.AuditCountAsync("job.lease_expire", foreign, world.ForeignOrg)).ShouldBe(1);
        }
        finally
        {
            await world.ExecuteAsync(
                $"drop trigger if exists {trigger} on public.job; drop function if exists public.{trigger}();");
        }
    }

    [Fact]
    public async Task Sweep_OneOrg_LeavesAnotherOrgsJobsUntouched()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        await world.SeedJobAsync(pool);
        var (mine, mineLease, _) = await world.ClaimAndMoveEndAsync(agent, TimeSpan.FromSeconds(-5));

        var foreignPool = await world.SeedPoolAsync(world.ForeignOrg);
        var foreignAgent = await world.SeedAgentAsync(foreignPool);
        await world.SeedJobAsync(foreignPool);
        var (foreign, foreignLease, _) = await world.ClaimAndMoveEndAsync(foreignAgent, TimeSpan.FromSeconds(-5));
        mine.ShouldNotBe(foreign);

        await world.OrgSweepHandler().SweepOrganizationAsync(world.Org, Token);

        (await world.JobAsync(mine)).State.ShouldBe("queued");
        (await world.LeasesAsync(mine)).Single(row => row.Id == mineLease).Outcome.ShouldBe("expired");
        (await world.JobAsync(foreign)).State.ShouldBe("leased");
        (await world.LeasesAsync(foreign)).Single(row => row.Id == foreignLease).Outcome.ShouldBe("active");
        (await world.AuditCountAsync("job.lease_expire", foreign, world.ForeignOrg)).ShouldBe(0);
    }

    [Fact]
    public async Task Scan_EnqueuesOneTenantTaskPerOrgWithWork_AndARepeatedFireOfTheCycleEnqueuesNothing()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var cycle = "2026-12-25T10:03";
        var pool = await world.SeedPoolAsync();
        await world.SeedJobAsync(pool);
        var foreignPool = await world.SeedPoolAsync(world.ForeignOrg);
        var foreignAgent = await world.SeedAgentAsync(foreignPool);
        await world.SeedJobAsync(foreignPool);
        await world.ClaimAndMoveEndAsync(foreignAgent, TimeSpan.FromSeconds(-5));

        await world.SweepHandler().HandleAsync(new ExpiredLeaseSweepPayload(cycle), null, Token);
        await world.SweepHandler().HandleAsync(new ExpiredLeaseSweepPayload(cycle), null, Token);

        var tasks = await world.PendingOrgTasksAsync(cycle);
        tasks.ShouldHaveSingleItem().ShouldBe((world.ForeignOrg, cycle));
        (await world.CountAsync(
            $"""
             select count(*) from public.task
              where task_type = '{ExpiredLeaseSweeps.OrgTaskType}'
                and idempotency_key = 'expired_lease_sweep_org:{world.ForeignOrg:D}:{cycle}'
                and queue = 'maintenance'
             """)).ShouldBe(1, "a repeated fire of the same cycle inserts nothing");
    }

    [Fact]
    public async Task Composition_ScanAndOrgHandlers_AreRegisteredWithTheSchedule()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var invokers = world.Host.Services.GetServices<ITaskHandlerInvoker>().ToList();
        var scan = invokers.Single(row => row.TaskType == ExpiredLeaseSweeps.ScanTaskType);
        scan.RequiresTenant.ShouldBeFalse();
        scan.OpensOwnTransactions.ShouldBeFalse();
        var org = invokers.Single(row => row.TaskType == ExpiredLeaseSweeps.OrgTaskType);
        org.RequiresTenant.ShouldBeTrue();
        org.OpensOwnTransactions.ShouldBeTrue("the org task opens one short scope per job or run");

        var schedule = world.Host.Services.GetServices<ScheduleDefinition>()
            .Where(row => row.Name == ExpiredLeaseSweeps.ScheduleName)
            .ShouldHaveSingleItem();
        schedule.Cron.ShouldBe("* * * * *");
        schedule.Queue.ShouldBe(EvidgateSweeps.MaintenanceQueue);
        schedule.TaskType.ShouldBe(ExpiredLeaseSweeps.ScanTaskType);

        var fireAt = new DateTimeOffset(2026, 12, 25, 10, 3, 42, TimeSpan.Zero);
        ExpiredLeaseSweeps.Cycle(fireAt).ShouldBe("2026-12-25T10:03");
        using var payload = JsonDocument.Parse(schedule.PayloadFactory(fireAt));
        payload.RootElement.GetProperty("cycle").GetString().ShouldBe("2026-12-25T10:03");
    }

    [Fact]
    public async Task Sweep_OpenJobsOfACompleteRun_AreCanceled_AndTheirLeasesReleased()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        await world.SeedJobAsync(pool, runId: run, age: TimeSpan.FromSeconds(30));
        var (leased, lease, epoch) = await world.ClaimAndMoveEndAsync(agent, TimeSpan.FromSeconds(90));
        var queued = await world.SeedJobAsync(pool, runId: run, age: TimeSpan.FromSeconds(10));
        await world.SetRunStateAsync(run, "complete");

        await world.SweepAsync();

        (await world.JobAsync(leased)).State.ShouldBe("canceled");
        (await world.JobAsync(leased)).Epoch.ShouldBe(epoch);
        (await world.JobAsync(queued)).State.ShouldBe("canceled");
        (await world.LeasesAsync(leased)).Single(row => row.Id == lease).Outcome.ShouldBe("released");
        (await world.AuditCountAsync("job.cancel", leased)).ShouldBe(1);
        (await world.AuditCountAsync("job.cancel", queued)).ShouldBe(1);
        (await world.AuditActorAsync("job.cancel", leased)).ShouldBe("system|system");
        (await world.AuditCountAsync("job.lease_expire", leased)).ShouldBe(0);
    }

    [Fact]
    public async Task Sweep_Definer_ListsAnOrgOnlyWhileItHasLeaseWork_AndOnlySweepRoleMayCallIt()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: database.Name);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        await world.SeedJobAsync(pool);

        (await OrgsWithLeaseWorkAsync(world)).ShouldNotContain(world.Org, "a queued job is no lease work");
        var (_, lease, _) = await world.ClaimAndMoveEndAsync(agent, TimeSpan.FromSeconds(90));
        (await OrgsWithLeaseWorkAsync(world)).ShouldNotContain(world.Org, "a live lease is no work yet");
        await world.SetLeaseEndAsync(lease, TimeSpan.FromSeconds(-5));
        (await OrgsWithLeaseWorkAsync(world)).ShouldContain(world.Org);
        (await _fixture.ScalarAsync<bool>(
            world.Database,
            "select has_function_privilege('evidgate_worker_sched', 'evidgate.orgs_with_job_lease_work(integer)', 'execute')"))
            .ShouldBeTrue();
    }

    private async Task<List<Guid>> OrgsWithLeaseWorkAsync(JobLeaseWorld world)
    {
        await using var connection = await new SweepRoleSource(_fixture, world.Database).OpenAsync(Token);
        await using var command = new NpgsqlCommand("select org_id from evidgate.orgs_with_job_lease_work(500)", connection);
        var organizations = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
        {
            organizations.Add(reader.GetGuid(0));
        }

        return organizations;
    }
}
