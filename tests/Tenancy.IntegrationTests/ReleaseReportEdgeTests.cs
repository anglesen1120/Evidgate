using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Application.Reports.Sections;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.ManualOutcomeTestData;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Boundary cases for the release report: a manual-only stored decision that lists no component evaluation guesses
/// no run even when one exists, the newest stored decision is chosen by creation time rather than insertion or id
/// order, a build with no stored decision writes none, and the release-only section is refused on the requirements
/// scope too.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ReleaseReportEdgeTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ReleaseReportEdgeTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task ManualOnlyDecisionWithNoComponentEvaluations_UsesNoRunAndGuessesNoCase()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var tenant = ReportTenant.Of(world);
        var release = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-manual-no-eval", ["api"]);
        var available = await ReleaseReportSeed.SeedRunAsync(world, tenant, "available", 2, ["passed", "passed"]);
        await ReleaseReportSeed.SeedDecisionAsync(
            world,
            release,
            await ReleaseReportSeed.SeedPolicyAsync(world, world.Project),
            "INCONCLUSIVE",
            ["manual_case_not_passed"],
            [],
            DateTimeOffset.UtcNow,
            manual: true);

        var report = await ReleaseReportDriver.BuildAsync(world, release, ReleaseReportDriver.ExecutionAndAutomatedSections);
        var execution = report.Section(ReportSectionIds.Execution).GetProperty("release_decision");
        execution.GetProperty("state").GetString().ShouldBe("recorded");
        execution.GetProperty("decision").GetString().ShouldBe("INCONCLUSIVE");
        execution.GetProperty("reasons").EnumerateArray().Single().GetString()!.ShouldContain("(manual_case_not_passed)");

        var api = report.AutomatedResults.GetProperty("components").EnumerateArray().Single();
        api.GetProperty("key").GetString().ShouldBe("api");
        var run = api.GetProperty("run");
        run.GetProperty("state").GetString().ShouldBe("none");
        run.GetProperty("note").GetString().ShouldNotBeNullOrWhiteSpace();
        run.TryGetProperty("decision", out _).ShouldBeFalse();
        run.GetProperty("reasons").GetArrayLength().ShouldBe(0);
        api.GetProperty("total_cases").GetInt32().ShouldBe(0);
        api.GetProperty("groups").GetArrayLength().ShouldBe(0);
        api.GetProperty("counts").EnumerateArray().ShouldAllBe(row => row.GetProperty("count").GetInt32() == 0);
        report.Payload.GetRawText().ShouldNotContain(available.Name(1));
        report.Payload.GetRawText().ShouldNotContain(available.Name(2));
    }

    [Fact]
    public async Task NewestStoredDecision_IsChosenByCreationTime_NotInsertionOrIdOrder()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var tenant = ReportTenant.Of(world);
        var release = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-newest-time", ["api"]);
        var policy = await ReleaseReportSeed.SeedPolicyAsync(world, world.Project);
        var newerRun = await ReleaseReportSeed.SeedRunAsync(world, tenant, "newer", 1, ["passed"]);
        var olderRun = await ReleaseReportSeed.SeedRunAsync(world, tenant, "older", 1, ["failed"]);
        var now = DateTimeOffset.UtcNow;

        // The later-created decision is inserted first, so its id is the smaller one: only created_at picks it.
        var newer = await ReleaseReportSeed.SeedDecisionAsync(
            world, release, policy, "PASS", [], [StoredComponent.Judged("api", newerRun, "PASS")], now.AddMinutes(5));
        var older = await ReleaseReportSeed.SeedDecisionAsync(
            world, release, policy, "FAIL", ["component_failed"],
            [StoredComponent.Judged("api", olderRun, "FAIL", "component_failed")], now);
        older.ShouldNotBe(newer);

        var report = await ReleaseReportDriver.BuildAsync(world, release, ReleaseReportDriver.ExecutionAndAutomatedSections);
        var execution = report.Section(ReportSectionIds.Execution).GetProperty("release_decision");
        execution.GetProperty("state").GetString().ShouldBe("recorded");
        execution.GetProperty("decision").GetString().ShouldBe("PASS");
        execution.GetProperty("decision_id").GetString().ShouldBe(newer.ToString("D"));

        var api = report.AutomatedResults.GetProperty("components").EnumerateArray().Single();
        api.GetProperty("run").GetProperty("state").GetString().ShouldBe("counted");
        api.GetProperty("run").GetProperty("run_id").GetString().ShouldBe(newerRun.RunId.ToString("D"));
        api.GetProperty("run").GetProperty("decision").GetString().ShouldBe("PASS");
        api.GetProperty("total_cases").GetInt32().ShouldBe(1);
        var counts = api.GetProperty("counts").EnumerateArray().ToDictionary(
            row => row.GetProperty("key").GetString()!, row => row.GetProperty("count").GetInt32());
        counts["passed"].ShouldBe(1);
        counts["failed"].ShouldBe(0);
        var unlinked = api.GetProperty("groups").EnumerateArray().Single();
        unlinked.GetProperty("cases").EnumerateArray().Single().GetProperty("name").GetString().ShouldBe(newerRun.Name(1));
    }

    [Fact]
    public async Task Build_WithNoStoredDecision_ReadsAbsentAndWritesNoDecisionRow()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var release = await ReleaseReportSeed.SeedReleaseAsync(world, ReportTenant.Of(world), "v-no-decision", ["api"]);
        await ReleaseReportSeed.SeedRunAsync(world, ReportTenant.Of(world), "unused", 1, ["passed"]);

        var before = await world.ScalarAsync<long>(
            $"select count(*) from public.release_decision where org_id = '{world.Org:D}' and release_id = '{release:D}'");
        before.ShouldBe(0);

        var report = await ReleaseReportDriver.BuildAsync(world, release, ReleaseReportDriver.ExecutionAndAutomatedSections);
        report.Section(ReportSectionIds.Execution).GetProperty("release_decision").GetProperty("state").GetString().ShouldBe("absent");
        report.AutomatedResults.GetProperty("components").EnumerateArray().Single()
            .GetProperty("run").GetProperty("state").GetString().ShouldBe("none");

        var after = await world.ScalarAsync<long>(
            $"select count(*) from public.release_decision where org_id = '{world.Org:D}' and release_id = '{release:D}'");
        after.ShouldBe(0);
    }

    [Fact]
    public async Task RequirementsScope_AutomatedResults_IsUnsupportedAtItsSectionIndexAndQueuesNothing()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var caseId = await world.CreateCaseAsync(world.Item, "Case for a requirement");
        var requirement = await ReleaseReportSeed.SeedRequirementAsync(world, world.Project, "A requirement", caseId);
        var queued = await ReleaseReportDriver.QueuedCountAsync(world);

        var refused = await ReleaseReportDriver.CreateAsync(
            world,
            new
            {
                scope_kind = ReportScopeKinds.Requirements,
                selected_ids = new[] { requirement },
                sections = new[] { ReportSectionIds.TestPlan, ReportSectionIds.AutomatedResults },
                language = "en",
            });

        Refused(refused, "/sections/1", "unsupported_section");
        (await ReleaseReportDriver.QueuedCountAsync(world)).ShouldBe(queued);
    }
}
