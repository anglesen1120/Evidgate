using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Usage.Application.GateMetrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;
using Authoring = Tenancy.IntegrationTests.AuthoringGeneratedScriptIntegrationTests;
using Script = Tenancy.IntegrationTests.AuthoringGeneratedScriptIntegrationTests.StabilityScript;
using World = Tenancy.IntegrationTests.AuthoringGeneratedScriptIntegrationTests.World;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The G2 share over stored run evidence: which script lineages the per-org read counts, and what the job
/// publishes. A run pattern is one letter per run, oldest first: G first-attempt green, R green on retry, X red,
/// L green local run, F green fork run, B green on another build.
/// </summary>
[Trait("Category", "Docker")]
public sealed class GateMetricG2Tests : IClassFixture<TenancyHostPool>
{
    private const string Build = """{"web":"1.0"}""";
    private const string OtherBuild = """{"web":"2.0"}""";

    private readonly PostgresTenancyFixture _fixture;
    private readonly Authoring _authoring;
    private readonly Authoring.StabilityFactsReader _facts = new();

    public GateMetricG2Tests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _authoring) = (fixture, new Authoring(fixture, hosts));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reader_ThreeGreensOnOneBuild_IsStable_AndGreensSplitOverTwoBuildsAreNot()
    {
        await using var world = await _authoring.StartStabilityWorldAsync(_facts);
        await LineageAsync(world, "one-build", "GGG");
        await LineageAsync(world, "two-builds", "GGB");

        (await ReadAsync(world)).ShouldBe(new AuthoringScriptStabilityFacts(2, 1));
    }

    [Fact]
    public async Task Reader_RetryGreenAmongGreens_BreaksTheStreak()
    {
        await using var world = await _authoring.StartStabilityWorldAsync(_facts);
        await LineageAsync(world, "retry-inside", "GGRG");
        await LineageAsync(world, "retry-third", "GGR");
        await LineageAsync(world, "retry-before", "RGGG");

        (await ReadAsync(world)).ShouldBe(new AuthoringScriptStabilityFacts(3, 1));
    }

    [Fact]
    public async Task Reader_LocalAndForkRuns_NeitherCountNorBreakAStreak()
    {
        await using var world = await _authoring.StartStabilityWorldAsync(_facts);
        await LineageAsync(world, "local-third", "GGL");
        await LineageAsync(world, "fork-third", "GGF");
        await LineageAsync(world, "local-between", "GGLG");

        (await ReadAsync(world)).ShouldBe(new AuthoringScriptStabilityFacts(3, 1));
    }

    [Fact]
    public async Task Reader_StreakOlderThanTheStateWindow_IsStillStable()
    {
        await using var world = await _authoring.StartStabilityWorldAsync(_facts);
        await LineageAsync(world, "old-streak", "GGG" + new string('X', 101));

        (await ReadAsync(world)).ShouldBe(new AuthoringScriptStabilityFacts(1, 1));
    }

    [Fact]
    public async Task Reader_LaterApprovedScriptOfALineage_NeitherRescuesNorSpoilsTheFirst()
    {
        await using var world = await _authoring.StartStabilityWorldAsync(_facts);
        var repaired = await _authoring.SeedStabilityEnvAsync(world);
        await RunAsync(world, await Authoring.ApproveStabilityScriptAsync(world, repaired, "repair-first"), "GGX");
        await RunAsync(world, await Authoring.ApproveStabilityScriptAsync(world, repaired, "repair-second"), "GGG");
        var rewritten = await _authoring.SeedStabilityEnvAsync(world);
        await RunAsync(world, await Authoring.ApproveStabilityScriptAsync(world, rewritten, "keep-first"), "GGG");
        await RunAsync(world, await Authoring.ApproveStabilityScriptAsync(world, rewritten, "keep-second"), "X");

        (await ReadAsync(world)).ShouldBe(new AuthoringScriptStabilityFacts(2, 1));
    }

    [Fact]
    public async Task Reader_FirstApprovalOutsideTheHalfOpenWindow_LeavesTheLineageOut()
    {
        await using var world = await _authoring.StartStabilityWorldAsync(_facts);
        var env = await _authoring.SeedStabilityEnvAsync(world);
        var old = await Authoring.ApproveStabilityScriptAsync(world, env, "old-first");
        await _fixture.ExecuteAsync(world.Database, $"""
            set session_replication_role = replica;
            update public.script_revision set approved_at = approved_at - interval '400 days'
             where script_id = '{old.ScriptId:D}';
            """);
        await RunAsync(world, await Authoring.ApproveStabilityScriptAsync(world, env, "old-second"), "GGG");
        var recent = await LineageAsync(world, "recent", "GGG");
        var approvedAt = new DateTimeOffset(await _fixture.ScalarAsync<DateTime>(
            world.Database,
            $"select approved_at from public.script_revision where script_id = '{recent.ScriptId:D}'"));

        (await ReadAsync(world, approvedAt, approvedAt.AddDays(1)))
            .ShouldBe(new AuthoringScriptStabilityFacts(1, 1));
        (await ReadAsync(world, approvedAt.AddDays(-1), approvedAt))
            .ShouldBe(new AuthoringScriptStabilityFacts(0, 0));
    }

    [Fact]
    public async Task Job_OrgWithOnlyApprovals_IsReadAndBelowTheFloorPublishesCountsWithoutAShare()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await _authoring.StartStabilityWorldAsync(_facts, database.Name);
        await LineageAsync(world, "stable", "GGG");
        await LineageAsync(world, "unstable", "GGX");
        await RemoveAuthoringActivityAsync(world);

        await RunJobAsync(world, TimeSpan.FromDays(14));

        using var report = await LatestG2Async(world.Database);
        var metric = report.RootElement.GetProperty("metrics").EnumerateArray().ShouldHaveSingleItem();
        metric.GetProperty("metric").GetString().ShouldBe("g2_three_of_three_share");
        metric.GetProperty("numerator").GetDecimal().ShouldBe(1m);
        metric.GetProperty("denominator").GetDecimal().ShouldBe(2m);
        metric.GetProperty("value").ValueKind.ShouldBe(JsonValueKind.Null);
        metric.GetProperty("unavailable_reason").GetString().ShouldBe("insufficient_sample");
        metric.GetProperty("sample_counts").GetProperty("sample_floor").GetInt32().ShouldBe(10);
        var clause = report.RootElement.GetProperty("clauses")[0];
        clause.GetProperty("note").GetString().ShouldBe(GateMetricClauses.G2ShareDefinition);
        clause.GetProperty("result").ValueKind.ShouldBe(JsonValueKind.Null);

        // A year and a quarter on, the same approvals lie before the window.
        await RunJobAsync(world, TimeSpan.FromDays(450));

        using var later = await LatestG2Async(world.Database);
        var empty = later.RootElement.GetProperty("metrics").EnumerateArray().ShouldHaveSingleItem();
        empty.GetProperty("unavailable_reason").GetString().ShouldBe("no_shipped_scripts");
        empty.GetProperty("denominator").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Job_TwoOrgsReachingTheFloorTogether_PublishOnePercentAndNoIdentifier()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var first = await _authoring.StartStabilityWorldAsync(_facts, database.Name);
        await using var second = await _authoring.StartStabilityWorldAsync(_facts, database.Name);
        var identifiers = new List<Guid> { first.Org, first.Project, second.Org, second.Project };
        foreach (var (world, pattern, index) in new[]
                 {
                     (first, "GGG", 1), (first, "GGG", 2), (first, "GGG", 3), (first, "GGG", 4), (first, "GGG", 5),
                     (first, "GGX", 6), (second, "GGG", 7), (second, "GGG", 8), (second, "GGX", 9),
                     (second, "GGX", 10),
                 })
        {
            identifiers.Add((await LineageAsync(world, "floor-" + index, pattern)).ScriptId);
        }

        await RunJobAsync(first, TimeSpan.FromDays(14));

        using var report = await LatestG2Async(database.Name);
        var metric = report.RootElement.GetProperty("metrics").EnumerateArray().ShouldHaveSingleItem();
        metric.GetProperty("numerator").GetDecimal().ShouldBe(7m);
        metric.GetProperty("denominator").GetDecimal().ShouldBe(10m);
        metric.GetProperty("value").GetDecimal().ShouldBe(70m);
        metric.GetProperty("unavailable_reason").ValueKind.ShouldBe(JsonValueKind.Null);
        report.RootElement.GetProperty("clauses")[0].GetProperty("result").GetBoolean().ShouldBeTrue();
        var body = report.RootElement.GetRawText();
        identifiers.ShouldAllBe(id => !body.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase));
        (await _fixture.ScalarAsync<long>(
            database.Name, "select count(*) from public.gate_metric_snapshot where gate = 'g1'")).ShouldBe(6);
    }

    private async Task<Script> LineageAsync(World world, string suffix, string pattern)
    {
        var script = await _authoring.SeedStabilityScriptAsync(world, suffix);
        await RunAsync(world, script, pattern);
        return script;
    }

    private async Task RunAsync(World world, Script script, string pattern)
    {
        for (var i = 0; i < pattern.Length; i++)
        {
            var kind = pattern[i];
            var run = await _authoring.QueueRunAsync(
                world,
                script,
                _facts,
                finishedAt: script.ApprovedAt.AddMinutes(5 + i),
                origin: kind == 'L' ? "local" : "ci",
                componentsJson: kind == 'B' ? OtherBuild : Build,
                passedFirst: kind is 'R' or 'X' ? 0 : 1,
                passedLater: kind == 'R' ? 1 : 0);
            if (kind == 'F')
            {
                _facts.Facts[run] = _facts.Facts[run] with { IsFork = true };
            }
        }

        await Authoring.RefreshStabilityAsync(world, script.ScriptId);
    }

    private static Task<AuthoringScriptStabilityFacts> ReadAsync(World world) =>
        ReadAsync(world, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

    private static async Task<AuthoringScriptStabilityFacts> ReadAsync(
        World world, DateTimeOffset from, DateTimeOffset to)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, null, true, Token);
        return await services.ServiceProvider.GetRequiredService<IAuthoringScriptStabilityReader>()
            .ReadAsync(world.Org, from, to, Token);
    }

    /// <summary>Leaves the organization's approvals as its only event, and proves G1's org list does not see it.</summary>
    private async Task RemoveAuthoringActivityAsync(World world)
    {
        await _fixture.ExecuteAsync(world.Database, $"""
            set session_replication_role = replica;
            delete from public.authoring_version where org_id = '{world.Org:D}';
            delete from public.authoring_generation where org_id = '{world.Org:D}';
            """);
        (await _fixture.ScalarAsync<long>(
            world.Database,
            "select count(*) from evidgate.gate_metric_org_ids(current_date - 30, current_date + 30, null, 100)"))
            .ShouldBe(0);
    }

    private async Task RunJobAsync(World world, TimeSpan ahead)
    {
        var sweep = new SweepRoleSource(_fixture, world.Database);
        var handler = new GateMetricSnapshotTaskHandler(
            new GateMetricOrgSource(sweep),
            new GateMetricSnapshotWriter(sweep),
            world.Api.Services.GetRequiredService<ITenantScopeFactory>(),
            world.Api.Services.GetRequiredService<IServiceScopeFactory>(),
            new ShiftedClock(ahead),
            NullLogger<GateMetricSnapshotTaskHandler>.Instance);

        // A page of one org proves the keyset paging over both org definers.
        await handler.HandleAsync(new GateMetricSnapshotPayload(1), null, Token);
    }

    private async Task<JsonDocument> LatestG2Async(string database)
    {
        using var host = new GateMetricRouteTests(_fixture).CreateHost(database, OperatorGateMode.Permitted);
        using var client = GateMetricRouteTests.CreateOperatorClient(host);
        var (status, body) = await GateMetricRouteTests.GetAsync(client, "/internal/operator/gate-metrics/g2/latest");
        status.ShouldBe(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body);
    }

    private sealed class ShiftedClock(TimeSpan ahead) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + ahead;
    }
}
