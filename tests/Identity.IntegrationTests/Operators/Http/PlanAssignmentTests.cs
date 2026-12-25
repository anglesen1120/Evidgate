using System.Diagnostics;
using System.Net;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Usage.Contracts;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Assigning a plan: atomic, replayable, seeded from the ledger, and never splitting an admission.</summary>
[Trait("Category", "Docker")]
public sealed class PlanAssignmentTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Assignment_CommitsWithItsAuditAndGrant_ReplaysByKey_AndRefusesAStaleBase()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        var first = await world.PlanAsync(100, aiCreditMicro: 7);
        var second = await world.PlanAsync(50);
        var key = Guid.CreateVersion7().ToString("D");

        var assigned = await world.AssignAsync(first, key: key);

        assigned.Status.ShouldBe(HttpStatusCode.OK, assigned.Body);
        assigned.Json.GetProperty("plan_revision_id").GetGuid().ShouldBe(first);
        assigned.Json.GetProperty("support_grant_id").GetGuid().ShouldBe(world.GrantId);
        assigned.ETag.ShouldBe($"\"{assigned.Id:D}\"");
        (await world.ScalarAsync<long>(
            """
            select count(*) from public.audit_log
             where org_id = @org and action = 'plan.assign' and actor_type = 'platform_operator'
               and actor_id = @operator and metadata->>'support_grant_id' = @grant
               and metadata->>'plan_revision_id' = @revision
            """,
            ("org", world.Org), ("operator", world.OperatorId.ToString("D")),
            ("grant", world.GrantId.ToString("D")), ("revision", first.ToString("D")))).ShouldBe(1L);
        (await SecurityEventCountAsync(world.Host, world.Org, "plan_assigned")).ShouldBe(1L);

        var replayed = await world.AssignAsync(first, key: key);
        replayed.Status.ShouldBe(HttpStatusCode.OK, replayed.Body);
        replayed.Id.ShouldBe(assigned.Id);
        var reused = await world.AssignAsync(second, assigned.ETag!, key);
        reused.Status.ShouldBe(HttpStatusCode.Conflict, reused.Body);
        reused.ErrorCode.ShouldBe("idempotency_conflict");
        var stale = await world.AssignAsync(second);
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed, stale.Body);
        stale.ETag.ShouldBe(assigned.ETag);
        (await world.AssignAsync(Guid.CreateVersion7(), assigned.ETag!)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await world.AssignmentCountAsync()).ShouldBe(1L);
        assigned.Json.GetProperty("previous_plan_revision_id").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        var moved = await world.AssignAsync(second, assigned.ETag!);
        moved.Status.ShouldBe(HttpStatusCode.OK, moved.Body);
        moved.Json.GetProperty("previous_plan_revision_id").GetGuid().ShouldBe(first);
        var back = await world.AssignAsync(first, moved.ETag!);
        back.Status.ShouldBe(HttpStatusCode.OK, back.Body);

        var view = await world.ViewAsync();
        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        view.ETag.ShouldBe(back.ETag);
        view.Json.GetProperty("status").GetString().ShouldBe("assigned");
        var results = view.Json.GetProperty("usage").EnumerateArray()
            .Single(u => u.GetProperty("metric").GetString() == "results");
        results.GetProperty("plan_limit").GetInt64().ShouldBe(100);
        results.GetProperty("used").GetDecimal().ShouldBe(0m);
        var ai = view.Json.GetProperty("usage").EnumerateArray()
            .Single(u => u.GetProperty("metric").GetString() == "ai_credit");
        ai.GetProperty("plan_limit").GetInt64().ShouldBe(7);
        (await AuditCountAsync(world.Host, world.Org, "plan.assignment_read")).ShouldBe(1L);
    }

    [Fact]
    public async Task SwitchingMidPeriod_MovesTheHeadroom_AndLeavesTheLedgerByteIdentical()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await SeedSettledAndReservedAsync(world, settled: 70, reserved: 10);
        var hundred = await world.PlanAsync(100);
        var sixty = await world.PlanAsync(60);
        var recorded = await RecordedAsync(world);

        var etag = await world.AssignedAsync(hundred);
        (await world.UsedAsync()).ShouldBe(80m, "the counter starts at what was settled and what is reserved");
        await world.ShouldHaveHeadroomAsync(20);
        etag = await world.AssignedAsync(sixty, etag);
        await world.ShouldHaveHeadroomAsync(0);
        await world.AssignedAsync(hundred, etag);
        await world.ShouldHaveHeadroomAsync(20);

        (await RecordedAsync(world)).ShouldBe(recorded);
        (await world.ScalarAsync<long>(
            "select count(*) from public.quota_counter where org_id = @org and quota_limit is not null",
            ("org", world.Org))).ShouldBe(0L, "a plan ceiling is never written into the counter");
    }

    [Fact]
    public async Task FirstAssignment_MeteredBatchInTheLedger_IsSeededOnce()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await SeedSettledAndReservedAsync(world, settled: 70, reserved: 10);

        await world.AssignedAsync(await world.PlanAsync(100));

        (await world.UsedAsync()).ShouldBe(80m, "a batch the ledger already holds is not counted as waiting too");
    }

    [Fact]
    public async Task PlanView_MeteredBatchInTheLedger_CountsItOnce()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await SeedSettledAndReservedAsync(world, settled: 70, reserved: 10);

        var view = await world.ViewAsync();

        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        view.Json.GetProperty("usage")[0].GetProperty("used").GetDecimal().ShouldBe(80m, view.Body);
        (await world.CounterCountAsync()).ShouldBe(0L, "the figure comes from the ledger, not from a counter");
    }

    [Fact]
    public async Task TheTenantsOwnCap_StillBinds_UnderARicherPlan()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await SeedCounterAsync(world, used: 0, cap: 5);

        await world.AssignedAsync(await world.PlanAsync(100));

        await world.ShouldHaveHeadroomAsync(5);
        (await world.ScalarAsync<decimal>(
            "select quota_limit from public.quota_counter where org_id = @org and project_id is null",
            ("org", world.Org))).ShouldBe(5m);
    }

    [Fact]
    public async Task ACounterAboveTheLedger_CannotBeReconciled_AndNothingIsWritten()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await SeedCounterAsync(world, used: 5, cap: null);

        var answer = await world.AssignAsync(await world.PlanAsync(100));

        answer.Status.ShouldBe(HttpStatusCode.Conflict, answer.Body);
        answer.ErrorCode.ShouldBe("plan_usage_unreconciled");
        (await world.AssignmentCountAsync()).ShouldBe(0L);
        (await world.UsedAsync()).ShouldBe(5m);
        (await AuditCountAsync(world.Host, world.Org, "plan.assign")).ShouldBe(0L);
    }

    [Fact]
    public async Task AuditFailure_RollsBackTheAssignmentAndTheSeededCounter()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var world = await PlanTestWorld.CreateAsync(dedicated);
        var plan = await world.PlanAsync(100);
        await world.SqlAsync(
            """
            create function public.plan_fail_audit() returns trigger language plpgsql as $$
            begin
              raise exception 'injected audit failure' using errcode = '23514';
            end
            $$;
            create trigger plan_fail_audit before insert on public.audit_log
              for each row when (new.action = 'plan.assign') execute function public.plan_fail_audit();
            """);

        var failed = await world.AssignAsync(plan);

        ((int)failed.Status).ShouldBeGreaterThanOrEqualTo(500, failed.Body);
        (await world.AssignmentCountAsync()).ShouldBe(0L);
        (await world.CounterCountAsync()).ShouldBe(0L);
    }

    [Fact]
    public async Task AnAssignment_WaitsForTheAdmissionInFlight_SoNoRequestIsJudgedUnderTwoRevisions()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        var etag = await world.AssignedAsync(await world.PlanAsync(100));
        var nothing = await world.PlanAsync(0);

        await using var services = world.Host.Services.CreateAsyncScope();
        var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, null, false, Token);
        Task<PlanAnswer> change;
        await using (scope)
        {
            var admitted = await services.ServiceProvider.GetRequiredService<IQuotaGate>()
                .CheckAsync(PlanTestWorld.Question(1, world.Project, null), Token);
            admitted.Decision.ShouldBe(QuotaDecision.Ok);

            change = world.AssignAsync(nothing, etag);
            await WaitForBlockedPlanLockAsync(world);
            change.IsCompleted.ShouldBeFalse("the assignment waits for the transaction that read the old ceiling");
            await scope.CommitAsync(Token);
        }

        var answer = await change;
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        (await world.UsedAsync()).ShouldBe(1m);
        (await world.AdmitAsync(1)).Decision.ShouldBe(QuotaDecision.Block);
    }

    /// <summary>Waits until a session queues on the organization's plan lock, so the race is real and not a sleep.</summary>
    private static async Task WaitForBlockedPlanLockAsync(PlanTestWorld world)
    {
        var waited = Stopwatch.StartNew();
        while (await world.ScalarAsync<long>(
                   """
                   select count(*) from pg_catalog.pg_locks l
                    where l.locktype = 'advisory' and not l.granted
                      and l.classid::int8 = (pg_catalog.hashtext('usage_plan')::int8 & 4294967295)
                      and l.objid::int8 = (pg_catalog.hashtext(@org)::int8 & 4294967295)
                   """,
                   ("org", world.Org.ToString("D"))) == 0)
        {
            waited.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10), "the assignment never queued on the plan lock");
            await Task.Delay(20, Token);
        }
    }

    /// <summary>
    /// A month with usage: most of the settled units in plain ledger rows, ten of them metered from an accepted batch,
    /// and one more accepted batch still waiting for its meter.
    /// </summary>
    private static Task SeedSettledAndReservedAsync(PlanTestWorld world, int settled, int reserved)
    {
        var metered = Guid.CreateVersion7();

        return world.SqlAsync(
            """
            set session_replication_role = replica;
            with batch as (
              insert into public.event_batch
                (id, org_id, run_id, producer_id, event_count, bytes_in, bytes_expanded, accepted, duplicate, request_id)
              values
                (@metered, @org, uuidv7(), 'shard-1', 10, 1, 1, 10, 0, 'seed'),
                (uuidv7(), @org, uuidv7(), 'shard-1', @reserved, 1, 1, @reserved, 0, 'seed'))
            insert into public.usage_ledger_entry
              (id, org_id, project_id, metric, quantity, unit, period, billing_key, occurred_at)
            values
              (uuidv7(), @org, @project, 'results', @settled - 10, 'count',
               to_char(now() at time zone 'UTC', 'YYYY-MM'), 'seed:' || @org::text, now()),
              (uuidv7(), @org, @project, 'results', 10, 'count',
               to_char(now() at time zone 'UTC', 'YYYY-MM'), @billing_key, now());
            insert into public.usage_price
              (id, org_id, metric, unit_price, currency, effective_from, rate_card_version)
            values (uuidv7(), @org, 'results', 0.5, 'USD', now() - interval '1 day', 'seed');
            set session_replication_role = origin;
            """,
            ("metered", metered), ("billing_key", UsageBatchAcceptedContract.BillingKey(metered)),
            ("org", world.Org), ("project", world.Project), ("settled", settled), ("reserved", reserved));
    }

    private static Task<string> RecordedAsync(PlanTestWorld world) => world.ScalarAsync<string>(
        """
        select concat_ws('|',
          (select md5(string_agg(l::text, ',' order by l.id)) from public.usage_ledger_entry l where l.org_id = @org),
          (select md5(string_agg(b::text, ',' order by b.id)) from public.event_batch b where b.org_id = @org),
          (select md5(coalesce(string_agg(p::text, ',' order by p::text), '')) from public.usage_price p))
        """,
        ("org", world.Org));

    private static Task SeedCounterAsync(PlanTestWorld world, int used, int? cap) => world.SqlAsync(
        """
        insert into public.quota_counter (id, org_id, project_id, period, metric, used, quota_limit, warn_ratio)
        values (uuidv7(), @org, null, to_char(now() at time zone 'UTC', 'YYYY-MM'), 'results', @used, @cap, 0.8)
        """,
        ("org", world.Org), ("used", used), ("cap", (object?)cap ?? DBNull.Value));
}
