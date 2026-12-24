using System.Net;
using System.Text.Json;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The operator usage route reads the organization's current-period totals under a usage:read grant: the same
/// numbers as the tenant summary, organization rows only, unavailable metrics null with a reason, and one audit
/// row per successful read.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OperatorUsageReadTests(DatabaseFixture fixture)
{
    private static readonly DateTimeOffset Warned = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);

    private static readonly string[] MetricKeys =
    [
        "metric", "used", "limit", "limit_source", "warned_at", "blocked_at", "unavailable_reason",
    ];

    [Fact]
    public async Task OperatorUsage_MatchesTenantSummary_WithOrgCounterAndProjectRows()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "usage-parity");
        await world.GrantAsync();
        await world.SeedCounterAsync(null, "results", 40m, 100m, warnedAt: Warned);
        await world.SeedCounterAsync(world.First, "results", 12m, 60m);
        await world.SeedCounterAsync(world.Second, "results", 28m, 80m);
        await world.SeedRollupAsync(world.First, "results", 12m);
        await world.SeedRollupAsync(world.Second, "results", 28m);

        var answer = await world.ReadUsageAsync();
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.AccessHeader.ShouldNotBeNullOrWhiteSpace();
        var tenant = await world.TenantSummaryAsync();
        var actual = answer.Json;
        var expected = UsageJson.Metrics(tenant);

        actual.GetProperty("period").GetString().ShouldBe(tenant.GetProperty("period").GetString());
        ShouldMatchTenant(expected, actual);
        ShouldBeOrganizationRowsOnly(actual);
        answer.Body.ShouldNotContain(world.First.ToString("D"));
        answer.Body.ShouldNotContain(world.Second.ToString("D"));

        var results = actual.GetProperty("metrics").EnumerateArray()
            .Single(metric => metric.GetProperty("metric").GetString() == "results");
        UsageJson.Number(results, "used").ShouldBe(40m);
        UsageJson.Number(results, "limit").ShouldBe(100m);
        UsageJson.Text(results, "limit_source").ShouldBe("own");
        UsageJson.Instant(results, "warned_at").ShouldBe(Warned);
        UsageJson.Text(results, "unavailable_reason").ShouldBeNull();

        // An unavailable metric reports no measurement and names the missing producer, never a zero.
        var unavailable = expected.Values.Where(metric => UsageJson.Text(metric, "unavailable_reason") is not null).ToList();
        unavailable.ShouldNotBeEmpty("the build has metrics whose producer has not landed");
        foreach (var metric in actual.GetProperty("metrics").EnumerateArray())
        {
            if (UsageJson.Text(metric, "unavailable_reason") is { Length: > 0 } reason)
            {
                UsageJson.Number(metric, "used").ShouldBeNull();
                UsageJson.Number(metric, "limit").ShouldBeNull();
                reason.ShouldNotBeNullOrWhiteSpace();
            }
        }
    }

    [Fact]
    public async Task OperatorUsage_WithoutOrgCounter_SumsProjectRollupsAndNeverSubstitutesZero()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "usage-rollup");
        await world.GrantAsync();
        await world.SeedCounterAsync(world.First, "results", 12m, 60m);
        await world.SeedCounterAsync(world.Second, "results", 28m, 80m);
        await world.SeedRollupAsync(world.First, "results", 12m);
        await world.SeedRollupAsync(world.Second, "results", 28m);

        var answer = await world.ReadUsageAsync();
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        var tenant = await world.TenantSummaryAsync();
        ShouldMatchTenant(UsageJson.Metrics(tenant), answer.Json);

        var results = answer.Json.GetProperty("metrics").EnumerateArray()
            .Single(metric => metric.GetProperty("metric").GetString() == "results");
        UsageJson.Number(results, "used").ShouldBe(40m, "the org total is the sum of the project roll-ups");
        UsageJson.Number(results, "limit").ShouldBeNull();
        UsageJson.Text(results, "limit_source").ShouldBeNull();
        UsageJson.Number(
            UsageJson.Metrics(tenant)["results"],
            "used").ShouldBe(40m);
    }

    [Fact]
    public async Task OperatorUsage_LimitSource_ReportsPlanOwnEqualAndNull()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "usage-limit");
        await world.GrantAsync();
        await world.SeedCounterAsync(null, "results", 10m, 100m);

        await AssertLimitAsync(world, 100m, "own");
        await world.AssignPlanAsync(60);
        await AssertLimitAsync(world, 60m, "plan");
        await world.AssignPlanAsync(150);
        await AssertLimitAsync(world, 100m, "own");
        await world.AssignPlanAsync(100);
        await AssertLimitAsync(world, 100m, "equal");

        var (otherOrg, _) = await world.AddOrgAsync("usage-limit-none");
        await world.GrantAsync(org: otherOrg);
        await world.SeedRollupAsync(null, "results", 7m, org: otherOrg);
        var noLimit = await world.ReadUsageAsync(otherOrg);
        noLimit.Status.ShouldBe(HttpStatusCode.OK, noLimit.Body);
        var noLimitResults = noLimit.Json.GetProperty("metrics").EnumerateArray()
            .Single(metric => metric.GetProperty("metric").GetString() == "results");
        UsageJson.Number(noLimitResults, "used").ShouldBe(7m);
        UsageJson.Number(noLimitResults, "limit").ShouldBeNull();
        UsageJson.Text(noLimitResults, "limit_source").ShouldBeNull();
    }

    [Fact]
    public async Task OperatorUsage_IgnoresQueryParameters_AndAlwaysAnswersOrganizationWide()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "usage-query");
        await world.GrantAsync();
        await world.SeedCounterAsync(null, "results", 9m, 50m);

        var plain = await world.ReadUsageAsync();
        var filtered = await world.ReadUsageAsync(
            query: $"?project_id={world.First:D}&limit=1&cursor=not-a-cursor");

        plain.Status.ShouldBe(HttpStatusCode.OK, plain.Body);
        filtered.Status.ShouldBe(HttpStatusCode.OK, filtered.Body);
        filtered.Body.ShouldBe(plain.Body);
    }

    [Fact]
    public async Task OperatorUsage_SuccessfulRead_WritesOneUsageSummaryAuditRowPerRead()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "usage-audit");
        var grant = await world.GrantAsync();
        await world.SeedCounterAsync(null, "results", 3m, 50m);

        var first = await world.ReadUsageAsync();
        first.Status.ShouldBe(HttpStatusCode.OK, first.Body);
        (await world.UsageReadAuditAsync(grant)).ShouldBe(1L);

        await using var connection = new Npgsql.NpgsqlConnection(world.Host.Fixture.OwnerConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                select object_id, actor_type, actor_id::text
                  from public.audit_log
                 where org_id = @org and action = 'support.read' and object_type = 'usage_summary'
                   and metadata->>'support_grant_id' = @grant
                """;
            command.Parameters.AddWithValue("org", world.Org);
            command.Parameters.AddWithValue("grant", grant.ToString("D"));
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            (await reader.ReadAsync(TestContext.Current.CancellationToken)).ShouldBeTrue();
            reader.GetString(0).ShouldBe(world.Org.ToString("D"));
            reader.GetString(1).ShouldBe("platform_operator");
            reader.GetString(2).ShouldBe(world.OperatorId.ToString("D"));
        }

        var second = await world.ReadUsageAsync();
        second.Status.ShouldBe(HttpStatusCode.OK, second.Body);
        (await world.UsageReadAuditAsync(grant)).ShouldBe(2L);
    }

    private static async Task AssertLimitAsync(OperatorUsageWorld world, decimal limit, string source)
    {
        var answer = await world.ReadUsageAsync();
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        var tenant = await world.TenantSummaryAsync();
        ShouldMatchTenant(UsageJson.Metrics(tenant), answer.Json);

        var results = answer.Json.GetProperty("metrics").EnumerateArray()
            .Single(metric => metric.GetProperty("metric").GetString() == "results");
        UsageJson.Number(results, "limit").ShouldBe(limit);
        UsageJson.Text(results, "limit_source").ShouldBe(source);
        UsageJson.Number(UsageJson.Metrics(tenant)["results"], "limit").ShouldBe(limit);
    }

    private static void ShouldMatchTenant(
        IReadOnlyDictionary<string, JsonElement> expected, JsonElement actual)
    {
        var metrics = UsageJson.Metrics(actual);
        metrics.Keys.Order(StringComparer.Ordinal).ShouldBe(expected.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, expectedMetric) in expected)
        {
            var actualMetric = metrics[name];
            UsageJson.Number(actualMetric, "used").ShouldBe(UsageJson.Number(expectedMetric, "used"), name + " used");
            UsageJson.Number(actualMetric, "limit").ShouldBe(UsageJson.Number(expectedMetric, "limit"), name + " limit");
            UsageJson.Instant(actualMetric, "warned_at")
                .ShouldBe(UsageJson.Instant(expectedMetric, "warned_at"), name + " warned_at");
            UsageJson.Instant(actualMetric, "blocked_at")
                .ShouldBe(UsageJson.Instant(expectedMetric, "blocked_at"), name + " blocked_at");
            UsageJson.Text(actualMetric, "unavailable_reason")
                .ShouldBe(UsageJson.Text(expectedMetric, "unavailable_reason"), name + " unavailable_reason");
        }
    }

    private static void ShouldBeOrganizationRowsOnly(JsonElement root)
    {
        root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
            .ShouldBe(["metrics", "period"]);
        foreach (var metric in root.GetProperty("metrics").EnumerateArray())
        {
            var keys = metric.EnumerateObject().Select(property => property.Name).ToList();
            keys.ShouldAllBe(key => MetricKeys.Contains(key, StringComparer.Ordinal));
            metric.TryGetProperty("metric", out _).ShouldBeTrue();
            keys.ShouldNotContain("projects");
            keys.ShouldNotContain("projects_status");
            keys.ShouldNotContain("scope");
            keys.ShouldNotContain("retry_after_seconds");
        }
    }
}
