using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.ManualOutcomeTestData;

namespace Tenancy.IntegrationTests;

/// <summary>
/// One read model across the run summary, requirement coverage and the manual_run report: the same fixture gives the
/// same counts everywhere, a correction moves one case, a case with no result is only not_executed, an open run stays
/// in its own summary, and the statement count does not grow with the size of the run.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualOutcomeTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ManualOutcomeTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task Summary_Coverage_AndManualRunReport_ShareOneFixture_AndAgree()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var caseA = await world.CreateCaseAsync(world.Item, "Outcome case A");
        var caseB = await world.CreateCaseAsync(world.Item, "Outcome case B");
        var viaItem = await AddRequirementAsync(world, "Pay by card", item: world.Item);
        var viaCase = await AddRequirementAsync(world, "Saved card only", manualCase: caseA);
        var (runId, runCases) = await CreateRunAsync(world, "Outcome run", caseA, caseB);

        // The first result is a failure and the second a correction: one case moves, every other count holds.
        (await AppendAsync(world, runId, runCases[caseA], "failed")).Status.ShouldBe(HttpStatusCode.Created);
        var failed = await SummaryAsync(world, runId);
        failed.Status.ShouldBe(HttpStatusCode.OK, failed.ErrorMessage);
        AssertOutcomeCounts(failed.Body.GetProperty("counts"), 2, 0, 1, 0, 0, 1);

        (await AppendAsync(world, runId, runCases[caseA], "passed")).Status.ShouldBe(HttpStatusCode.Created);
        var corrected = await SummaryAsync(world, runId);
        corrected.Status.ShouldBe(HttpStatusCode.OK, corrected.ErrorMessage);
        AssertOutcomeCounts(corrected.Body.GetProperty("counts"), 2, 1, 0, 0, 0, 1);

        // Case B has no result: only not_executed, never passed or skipped.
        (await AppendAsync(world, runId, runCases[caseB], "passed")).Status.ShouldBe(HttpStatusCode.Created);
        var recordB = await SummaryAsync(world, runId);
        recordB.Status.ShouldBe(HttpStatusCode.OK, recordB.ErrorMessage);
        AssertOutcomeCounts(recordB.Body.GetProperty("counts"), 2, 2, 0, 0, 0, 0);

        // While the run is open the summary shows its results; coverage still says not_executed for every case.
        var openCoverage = await CoverageAsync(world, viaItem);
        openCoverage.Status.ShouldBe(HttpStatusCode.OK, openCoverage.ErrorMessage);
        AssertOutcomeCounts(openCoverage.Body.GetProperty("result_counts"), 2, 0, 0, 0, 0, 2);
        openCoverage.Body.GetProperty("cases").EnumerateArray().ShouldAllBe(item =>
            item.GetProperty("result_availability").GetString() == "not_executed"
            && item.GetProperty("latest_result").ValueKind == JsonValueKind.Null);
        Refused(await ReportCreateAsync(world, "manual_run", [runId], ["execution"]), "/selected_ids", "run_not_closed");

        var closed = await world.CloseRunAsync(runId);
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);

        var summary = await SummaryAsync(world, runId);
        summary.Status.ShouldBe(HttpStatusCode.OK, summary.ErrorMessage);
        summary.Text("state").ShouldBe("closed");
        summary.Id("manual_run_id").ShouldBe(runId);
        AssertOutcomeCounts(summary.Body.GetProperty("counts"), 2, 2, 0, 0, 0, 0);

        // The feature row and both requirement rows carry the same numbers as coverage.
        var features = summary.Body.GetProperty("features").EnumerateArray().ToArray();
        features.Length.ShouldBe(1);
        features[0].Id("feature_node_id").ShouldBe(world.ChildNode);
        features[0].Text("title").ShouldBe("Payment");
        AssertOutcomeCounts(features[0].GetProperty("counts"), 2, 2, 0, 0, 0, 0);

        var requirements = summary.Body.GetProperty("requirements").EnumerateArray()
            .ToDictionary(row => row.Id("requirement_id"));
        requirements.Keys.ShouldBe(new[] { viaItem, viaCase }, ignoreOrder: true);
        AssertOutcomeCounts(requirements[viaItem].GetProperty("counts"), 2, 2, 0, 0, 0, 0);
        AssertOutcomeCounts(requirements[viaCase].GetProperty("counts"), 1, 1, 0, 0, 0, 0);

        var coverage = await CoverageAsync(world, viaItem);
        coverage.Status.ShouldBe(HttpStatusCode.OK, coverage.ErrorMessage);
        AssertOutcomeCounts(coverage.Body.GetProperty("result_counts"), 2, 2, 0, 0, 0, 0);
        var coverageCases = coverage.Body.GetProperty("cases").EnumerateArray().ToDictionary(row => row.Id("case_id"));
        coverageCases.Keys.ShouldBe(new[] { caseA, caseB }, ignoreOrder: true);
        coverageCases.Values.ShouldAllBe(item =>
            item.GetProperty("result_availability").GetString() == "recorded"
            && item.GetProperty("latest_result").GetProperty("status").GetString() == "passed"
            && item.GetProperty("latest_result").GetProperty("manual_run_id").GetGuid() == runId);
        var directCoverage = await CoverageAsync(world, viaCase);
        AssertOutcomeCounts(directCoverage.Body.GetProperty("result_counts"), 1, 1, 0, 0, 0, 0);

        // The report of that run repeats the summary numbers; the plan names the run and the label is the manual-run one.
        var payload = await BuildReportAsync(world, "manual_run", [runId], ["test_plan", "execution"]);
        var execution = Section(payload, "execution");
        AssertReportCounts(execution, 2, 2, 0, 0, 0, 0);
        execution.GetProperty("release_decision").GetProperty("state").GetString().ShouldBe("not_applicable");
        var plan = Section(payload, "test_plan");
        var scope = plan.GetProperty("scope");
        scope.GetProperty("kind").GetString().ShouldBe("manual_run");
        scope.GetProperty("kind_label").GetString().ShouldBe("Manual run");
        var selected = scope.GetProperty("selected").EnumerateArray().Single();
        selected.GetProperty("id").GetGuid().ShouldBe(runId);
        selected.GetProperty("title").GetString().ShouldBe("Outcome run");

        // A requirement scope report reads the latest closed run as well.
        var requirementReport = await BuildReportAsync(world, "requirements", [viaItem], ["execution"]);
        AssertReportCounts(Section(requirementReport, "execution"), 2, 2, 0, 0, 0, 0);
    }

    [Fact]
    public async Task OpenRun_ShowsInItsOwnSummary_ButNeverInCoverageOrReport()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var caseA = await world.CreateCaseAsync(world.Item, "Open case A");
        var caseB = await world.CreateCaseAsync(world.Item, "Open case B");
        var requirement = await AddRequirementAsync(world, "Reached by the item", item: world.Item);
        var (runId, runCases) = await CreateRunAsync(world, "Open run", caseA, caseB);
        (await AppendAsync(world, runId, runCases[caseA], "failed")).Status.ShouldBe(HttpStatusCode.Created);

        var summary = await SummaryAsync(world, runId);
        summary.Status.ShouldBe(HttpStatusCode.OK, summary.ErrorMessage);
        summary.Text("state").ShouldBe("open");
        AssertOutcomeCounts(summary.Body.GetProperty("counts"), 2, 0, 1, 0, 0, 1);

        var coverage = await CoverageAsync(world, requirement);
        coverage.Status.ShouldBe(HttpStatusCode.OK, coverage.ErrorMessage);
        AssertOutcomeCounts(coverage.Body.GetProperty("result_counts"), 2, 0, 0, 0, 0, 2);
        coverage.Body.GetProperty("cases").EnumerateArray().ShouldAllBe(item =>
            item.GetProperty("result_availability").GetString() == "not_executed"
            && item.GetProperty("latest_result").ValueKind == JsonValueKind.Null);

        // No scope reads an open run: manual_run refuses it; requirement and feature scopes state none.
        Refused(await ReportCreateAsync(world, "manual_run", [runId], ["execution"]), "/selected_ids", "run_not_closed");
        var requirementReport = await BuildReportAsync(world, "requirements", [requirement], ["execution"]);
        Section(requirementReport, "execution").GetProperty("manual").GetProperty("state").GetString().ShouldBe("none");
        var featureReport = await BuildReportAsync(world, "feature_nodes", [world.ChildNode], ["execution"]);
        Section(featureReport, "execution").GetProperty("manual").GetProperty("state").GetString().ShouldBe("none");

        var closed = await world.CloseRunAsync(runId);
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);

        var closedCoverage = await CoverageAsync(world, requirement);
        AssertOutcomeCounts(closedCoverage.Body.GetProperty("result_counts"), 2, 0, 1, 0, 0, 1);
        var closedReport = await BuildReportAsync(world, "requirements", [requirement], ["execution"]);
        AssertReportCounts(Section(closedReport, "execution"), 2, 0, 1, 0, 0, 1);
    }

    [Fact]
    public async Task StatementCount_SummaryAndCoverage_DoNotGrowWithCaseCount()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var requirement = await AddRequirementAsync(world, "All bulk cases", item: world.Item);
        var small = await world.SeedBulkCasesAsync(world.Item, "TEN", 10);
        var large = await world.SeedBulkCasesAsync(world.Item, "BIG", 500);
        var (smallRun, _) = await CreateRunAsync(world, "Ten cases", small);
        var (largeRun, _) = await CreateRunAsync(world, "Five hundred cases", large);
        (await world.CloseRunAsync(smallRun)).Status.ShouldBe(HttpStatusCode.OK);
        (await world.CloseRunAsync(largeRun)).Status.ShouldBe(HttpStatusCode.OK);

        var smallSummary = await CountAsync(world, () => SummaryAsync(world, smallRun));
        var largeSummary = await CountAsync(world, () => SummaryAsync(world, largeRun));
        var smallCoverage = await CountAsync(world, () => CoverageAsync(world, requirement));
        var largeCoverage = await CountAsync(world, () => CoverageAsync(world, requirement));

        smallSummary.Total.ShouldBe(largeSummary.Total);
        smallCoverage.Total.ShouldBe(largeCoverage.Total);
        smallSummary.DataModel.ShouldBe(1);
        smallCoverage.DataModel.ShouldBe(1);
        largeSummary.DataModel.ShouldBe(1);
        largeCoverage.DataModel.ShouldBe(1);
        TestContext.Current.SendDiagnosticMessage(
            $"summary statements 10-case={smallSummary.Total} 500-case={largeSummary.Total}; coverage statements 10-case={smallCoverage.Total} 500-case={largeCoverage.Total}");
    }

    private static async Task<(int Total, int DataModel)> CountAsync(ManualRunWorld world, Func<Task<ApiAnswer>> call)
    {
        world.Api.Statements.Clear();
        var answer = await call();
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var statements = world.Api.Statements.Snapshot().ToArray();
        return (
            statements.Length,
            statements.Count(statement =>
                statement.Contains("public.manual_result", StringComparison.Ordinal)
                && statement.Contains("public.manual_run_case", StringComparison.Ordinal)));
    }
}
