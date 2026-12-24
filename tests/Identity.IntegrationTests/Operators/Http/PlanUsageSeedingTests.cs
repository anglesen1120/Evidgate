using System.Net;
using Evidgate.Testing;
using Evidgate.Modules.Usage.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>What counts as this month's use at a first assignment, and what a later change leaves behind.</summary>
[Trait("Category", "Docker")]
public sealed class PlanUsageSeedingTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UsageBilledIntoThisMonthFromAnEarlierOne_AndCorrections_AreNotSeeded()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await world.SqlAsync(
            """
            set session_replication_role = replica;
            insert into public.usage_ledger_entry
              (id, org_id, project_id, metric, quantity, unit, period, original_period, adjustment_of, reason,
               billing_key, occurred_at)
            values
              (@entry, @org, @project, 'results', 70, 'count', to_char(now() at time zone 'UTC', 'YYYY-MM'),
               null, null, null, 'now:' || @org::text, now()),
              (uuidv7(), @org, @project, 'results', 500, 'count', to_char(now() at time zone 'UTC', 'YYYY-MM'),
               to_char((now() at time zone 'UTC') - interval '1 month', 'YYYY-MM'), null, null, 'late:' || @org::text,
               now() - interval '40 days'),
              (uuidv7(), @org, @project, 'results', -5, 'count', to_char(now() at time zone 'UTC', 'YYYY-MM'),
               null, @entry, 'a correction', 'fix:' || @org::text, now());
            set session_replication_role = origin;
            """,
            ("entry", Guid.CreateVersion7()), ("org", world.Org), ("project", world.Project));

        await world.AssignedAsync(await world.PlanAsync(100));

        (await world.UsedAsync()).ShouldBe(70m);
    }

    [Fact]
    public async Task AnUnassignedOrganization_IsShownWithWhatAnAssignmentWouldSeed()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await world.SqlAsync(
            """
            set session_replication_role = replica;
            insert into public.usage_ledger_entry
              (id, org_id, project_id, metric, quantity, unit, period, billing_key, occurred_at)
            values (uuidv7(), @org, @project, 'results', 80, 'count', to_char(now() at time zone 'UTC', 'YYYY-MM'),
                    'seed:' || @org::text, now());
            set session_replication_role = origin;
            """,
            ("org", world.Org), ("project", world.Project));

        var view = await world.ViewAsync();

        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        view.Json.GetProperty("status").GetString().ShouldBe("unassigned");
        view.Json.GetProperty("usage")[0].GetProperty("used").GetDecimal().ShouldBe(80m, view.Body);
        (await world.CounterCountAsync()).ShouldBe(0L, "a view writes no counter");
    }

    [Fact]
    public async Task ARefusalStamp_GoesWhenTheCeilingRises_AlsoUnderAnOwnCap()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await world.SqlAsync(
            """
            insert into public.quota_counter (id, org_id, project_id, period, metric, used, quota_limit, warn_ratio)
            values (uuidv7(), @org, null, to_char(now() at time zone 'UTC', 'YYYY-MM'), 'results', 0, 1000, 0.8)
            """,
            ("org", world.Org));
        var etag = await world.AssignedAsync(await world.PlanAsync(1));
        var month = await world.ScalarAsync<string>("select to_char(now() at time zone 'UTC', 'YYYY-MM')");
        await using (var services = world.Host.Services.CreateAsyncScope())
        {
            await services.ServiceProvider.GetRequiredService<IQuotaBlockStamp>()
                .StampAsync(world.Org, PlanTestWorld.Question(2, world.Project, month), Token);
        }

        (await StampedAsync(world)).ShouldBe(1L, "a plan refusal is stamped");

        etag = await world.AssignedAsync(await world.PlanAsync(1), etag);
        (await StampedAsync(world)).ShouldBe(1L, "the same ceiling keeps the stamp");

        await world.AssignedAsync(await world.PlanAsync(100), etag);
        (await StampedAsync(world)).ShouldBe(0L);
    }

    [Fact]
    public async Task AStampOnACounterWithoutACap_IsNotClearedByAHandEdit()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await world.AssignedAsync(await world.PlanAsync(1));
        await world.SqlAsync(
            "update public.quota_counter set blocked_at = now() where org_id = @org", ("org", world.Org));

        var refused = await Should.ThrowAsync<Npgsql.PostgresException>(() => world.SqlAsync(
            "update public.quota_counter set blocked_at = null where org_id = @org", ("org", world.Org)));

        refused.SqlState.ShouldBe("23514");
    }

    [Fact]
    public async Task APeriodBeforeTheFirstAssignment_IsStillBoundByThePlan()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await world.AssignedAsync(await world.PlanAsync(2));
        var past = await world.ScalarAsync<string>(
            "select to_char((now() at time zone 'UTC') - interval '1 month', 'YYYY-MM')");

        (await world.AdmitAsync(3, period: past)).Decision.ShouldBe(QuotaDecision.Block);
        (await world.AdmitAsync(2, period: past)).Decision.ShouldNotBe(QuotaDecision.Block);
    }

    [Fact]
    public async Task ChangingOneOrganization_LeavesAnotherPlannedOneAsItWas()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        var other = await SeedOrgAsync(world.Host, "second");
        var otherProject = await SeedProjectAsync(world.Host, other, "second-project");
        var otherAdmin = await world.Host.SignInMemberAsync(world.Tenant, other, otherProject);
        await world.ApprovedGrantAsync(other, otherProject, otherAdmin, "billing:write");
        var etag = await world.AssignedAsync(await world.PlanAsync(10));
        var assigned = await world.AssignAsync(await world.PlanAsync(5), org: other);
        assigned.Status.ShouldBe(HttpStatusCode.OK, assigned.Body);

        await world.AssignedAsync(await world.PlanAsync(0), etag);

        (await world.AdmitAsync(5, other, otherProject)).Decision.ShouldNotBe(QuotaDecision.Block);
        (await world.AdmitAsync(1, other, otherProject)).Decision.ShouldBe(QuotaDecision.Block);
    }

    [Fact]
    public async Task ALaterRevisionOfTheSamePlan_DoesNotMoveAnAssignedOrganization()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        var code = PlanTestWorld.NewCode();
        var first = await world.PublishAsync(code, PlanTestWorld.Terms(10));
        first.Status.ShouldBe(HttpStatusCode.OK, first.Body);
        await world.AssignedAsync(first.Id);

        var second = await world.PublishAsync(code, PlanTestWorld.Terms(99), first.ETag!);

        second.Status.ShouldBe(HttpStatusCode.OK, second.Body);
        await world.ShouldHaveHeadroomAsync(10);
    }

    private static Task<long> StampedAsync(PlanTestWorld world) => world.ScalarAsync<long>(
        "select count(*) from public.quota_counter where org_id = @org and project_id is null and blocked_at is not null",
        ("org", world.Org));
}
