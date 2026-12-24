using Evidgate.Modules.Usage.Contracts;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The quota gate under an assigned plan, and unchanged without one.</summary>
[Trait("Category", "Docker")]
public sealed class PlanGateTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TwentyParallelRequestsForTheLastUnit_ExactlyOnePasses()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await world.AssignedAsync(await world.PlanAsync(1));
        using var connections = new SemaphoreSlim(10);

        var verdicts = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            await connections.WaitAsync(Token);
            try
            {
                return (await world.AdmitAsync(1)).Decision;
            }
            finally
            {
                connections.Release();
            }
        }));

        verdicts.Count(v => v != QuotaDecision.Block).ShouldBe(1);
        (await world.UsedAsync()).ShouldBe(1m);
    }

    [Fact]
    public async Task ARefusedRequest_LeavesEveryCounterAsItWas()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await world.AssignedAsync(await world.PlanAsync(10));
        await world.SqlAsync(
            """
            insert into public.quota_counter (id, org_id, project_id, period, metric, used, quota_limit, warn_ratio)
            values (uuidv7(), @org, @project, to_char(now() at time zone 'UTC', 'YYYY-MM'), 'results', 0, 100, 0.8)
            """,
            ("org", world.Org), ("project", world.Project));
        var before = await CountersAsync(world);

        var refused = await world.AdmitAsync(11);

        refused.Decision.ShouldBe(QuotaDecision.Block);
        refused.Limit.ShouldBe(10m);
        (await CountersAsync(world)).ShouldBe(before, "a refusal in one scope charges neither");
    }

    [Fact]
    public async Task ANewMonth_UsesTheCurrentPlan_WithFreshUsage()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        var etag = await world.AssignedAsync(await world.PlanAsync(2));
        (await world.AdmitAsync(2)).Decision.ShouldNotBe(QuotaDecision.Block);
        (await world.AdmitAsync(1)).Decision.ShouldBe(QuotaDecision.Block);
        await world.AssignedAsync(await world.PlanAsync(3), etag);
        var next = await world.ScalarAsync<string>(
            "select to_char((now() at time zone 'UTC') + interval '1 month', 'YYYY-MM')");

        (await world.AdmitAsync(3, period: next)).Decision.ShouldNotBe(QuotaDecision.Block);
        var over = await world.AdmitAsync(1, period: next);

        over.Decision.ShouldBe(QuotaDecision.Block);
        over.Limit.ShouldBe(3m);
    }

    [Fact]
    public async Task AZeroLimit_AllowsNoNewUse()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await world.AssignedAsync(await world.PlanAsync(0));

        var refused = await world.AdmitAsync(1);

        refused.Decision.ShouldBe(QuotaDecision.Block);
        (await world.UsedAsync()).ShouldBe(0m);
    }

    [Fact]
    public async Task AnUnassignedOrganization_AndAnotherOne_AreNotTouched()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        var other = await SeedOrgAsync(world.Host, "unassigned");
        var otherProject = await SeedProjectAsync(world.Host, other, "unassigned-project");
        await world.AssignedAsync(await world.PlanAsync(1));

        var unlimited = await world.AdmitAsync(1_000_000, other, otherProject);

        unlimited.Decision.ShouldBe(QuotaDecision.Ok);
        (await world.CounterCountAsync(other)).ShouldBe(0L, "an organization without a plan has no counter");
        (await world.AssignmentCountAsync(other)).ShouldBe(0L);
    }

    [Fact]
    public async Task TheCeilingRead_IsOneIndexedLookup()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        await world.AssignedAsync(await world.PlanAsync(100));
        await world.SqlAsync(
            """
            set session_replication_role = replica;
            insert into public.usage_plan_assignment
              (id, org_id, seq, plan_revision_id, results_limit, ai_credit_limit_micro, grant_id, operator_id,
               request_key, request_hash)
            select uuidv7(), case when n % 2 = 0 then @org else uuidv7() end, n + 1, a.plan_revision_id,
                   a.results_limit, a.ai_credit_limit_micro, a.grant_id, a.operator_id, 'bulk-' || n, a.request_hash
              from public.usage_plan_assignment a, generate_series(1, 5000) as n
             where a.org_id = @org and a.seq = 1;
            set session_replication_role = origin;
            analyze public.usage_plan_assignment;
            """,
            ("org", world.Org));

        var plan = await ExplainAsync(world);

        TestContext.Current.TestOutputHelper!.WriteLine(plan);
        plan.ShouldContain("usage_plan_assignment_org_seq_key");
        plan.ShouldNotContain("Seq Scan");
        plan.ShouldNotContain("Sort");
    }

    /// <summary>The ceiling function's read, planned as the application role under the organization's policy.</summary>
    private static async Task<string> ExplainAsync(PlanTestWorld world)
    {
        var database = new NpgsqlConnectionStringBuilder(world.Host.Fixture.OwnerConnectionString).Database!;
        await using var connection = await world.Host.Fixture.OpenSuperuserAsync(database, Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await using var command = connection.CreateCommand();
        // The read is taken from the function's own body, so a changed one is the one planned.
        command.CommandText =
            "select prosrc from pg_catalog.pg_proc where oid = 'evidgate.usage_plan_results_limit(uuid)'::regprocedure";
        var body = (string)(await command.ExecuteScalarAsync(Token))!;
        var start = body.IndexOf("return (", StringComparison.Ordinal) + "return (".Length;
        var read = body[start..body.IndexOf(");", start, StringComparison.Ordinal)]
            .Replace("p_org_id", $"'{world.Org:D}'::uuid", StringComparison.Ordinal);
        command.CommandText = $"""
            set local role evidgate_app;
            set local evidgate.org_id = '{world.Org:D}';
            explain (analyze, buffers) {read}
            """;
        var lines = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Token);
        do
        {
            while (await reader.ReadAsync(Token))
            {
                lines.Add(reader.GetString(0));
            }
        }
        while (await reader.NextResultAsync(Token));

        return string.Join('\n', lines);
    }

    private static Task<string> CountersAsync(PlanTestWorld world) =>
        world.ScalarAsync<string>(
            """
            select string_agg(coalesce(project_id::text, '-') || ':' || used || ':' || coalesce(quota_limit::text, '-'),
                              ',' order by project_id)
              from public.quota_counter where org_id = @org
            """,
            ("org", world.Org));
}
