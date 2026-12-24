using System.Globalization;
using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.ManualOutcomeTestData;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Outcome boundary tests for manual runs: two closed runs for one case resolve by executed_at, seq and id; an
/// open run never overrides them; summary and coverage statement counts stay flat from ten to five hundred cases.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualOutcomeBoundaryTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ManualOutcomeBoundaryTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task Coverage_TwoClosedRunsForOneCase_UsesExecutedAtThenSeqThenId_OpenRunNeverOverrides()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var caseA = await world.CreateCaseAsync(world.Item, "Two-run manual case");
        var requirement = await AddRequirementAsync(world, "Latest closed result", item: world.Item);
        var member = await world.ScalarAsync<Guid>(
            $"select id from public.membership where org_id = '{world.Org:D}' and user_id = '{world.Admin:D}' and status = 'active' limit 1");

        // Old run executed earlier but closed later: the execution time, not close order, must pick the result.
        var (oldRun, oldCases) = await CreateRunAsync(world, "Old execution", caseA);
        var (newRun, newCases) = await CreateRunAsync(world, "New execution", caseA);
        var oldResult = Guid.Parse("0192f0a0-0000-7000-8000-000000000101");
        var newResult = Guid.Parse("0192f0a0-0000-7000-8000-000000000102");
        await InsertResultAsync(world, oldRun, oldCases[caseA], member, oldResult, 1, "passed", "2026-12-20T10:00:00.000000Z");
        await InsertResultAsync(world, newRun, newCases[caseA], member, newResult, 1, "failed", "2026-12-21T10:00:00.000000Z");
        (await world.CloseRunAsync(newRun)).Status.ShouldBe(HttpStatusCode.OK);
        (await world.CloseRunAsync(oldRun)).Status.ShouldBe(HttpStatusCode.OK);

        var first = await CoverageAsync(world, requirement);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        AssertOutcomeCounts(first.Body.GetProperty("result_counts"), 1, 0, 1, 0, 0, 0);
        var firstLatest = Latest(first, caseA);
        firstLatest.Text("status").ShouldBe("failed", "executed_at desc beats the later close of the older run");
        firstLatest.Id("manual_run_id").ShouldBe(newRun);
        AssertOutcomeCounts((await SummaryAsync(world, oldRun)).Body.GetProperty("counts"), 1, 1, 0, 0, 0, 0);
        AssertOutcomeCounts((await SummaryAsync(world, newRun)).Body.GetProperty("counts"), 1, 0, 1, 0, 0, 0);

        // Same execution time and sequence as the new run, higher result id: the id breaks the tie.
        var (tieRun, tieCases) = await CreateRunAsync(world, "Same instant tie", caseA);
        var tieResult = Guid.Parse("0192f0a0-0000-7000-8000-000000000109");
        await InsertResultAsync(world, tieRun, tieCases[caseA], member, tieResult, 1, "blocked", "2026-12-21T10:00:00.000000Z");
        (await world.CloseRunAsync(tieRun)).Status.ShouldBe(HttpStatusCode.OK);

        var tied = await CoverageAsync(world, requirement);
        tied.Status.ShouldBe(HttpStatusCode.OK, tied.ErrorMessage);
        AssertOutcomeCounts(tied.Body.GetProperty("result_counts"), 1, 0, 0, 1, 0, 0);
        var tiedLatest = Latest(tied, caseA);
        tiedLatest.Text("status").ShouldBe("blocked", "equal executed_at and seq fall to id desc");
        tiedLatest.Id("manual_run_id").ShouldBe(tieRun);

        // A second result in the same run at the same execution time wins by seq over the blocked tie.
        var (seqRun, seqCases) = await CreateRunAsync(world, "Sequence correction", caseA);
        var seqOne = Guid.Parse("0192f0a0-0000-7000-8000-000000000103");
        var seqTwo = Guid.Parse("0192f0a0-0000-7000-8000-000000000104");
        await InsertResultAsync(world, seqRun, seqCases[caseA], member, seqOne, 1, "passed", "2026-12-21T10:00:00.000000Z");
        await InsertResultAsync(world, seqRun, seqCases[caseA], member, seqTwo, 2, "skipped", "2026-12-21T10:00:00.000000Z");
        (await world.CloseRunAsync(seqRun)).Status.ShouldBe(HttpStatusCode.OK);

        var sequenced = await CoverageAsync(world, requirement);
        sequenced.Status.ShouldBe(HttpStatusCode.OK, sequenced.ErrorMessage);
        AssertOutcomeCounts(sequenced.Body.GetProperty("result_counts"), 1, 0, 0, 0, 1, 0);
        var sequencedCase = sequenced.Body.GetProperty("cases").EnumerateArray().Single(row => row.Id("case_id") == caseA);
        sequencedCase.Text("result_availability").ShouldBe("recorded");
        var sequencedLatest = sequencedCase.GetProperty("latest_result");
        sequencedLatest.Text("status").ShouldBe("skipped", "the higher seq wins within its run and over the equal-time ties");
        sequencedLatest.Id("manual_run_id").ShouldBe(seqRun);
        sequencedLatest.GetProperty("executed_at").GetDateTimeOffset().ToUniversalTime().ShouldBe(
            DateTimeOffset.Parse("2026-12-21T10:00:00Z", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime());

        // An open run with a later result stays in its own summary and out of coverage and every report.
        var (openRun, openCases) = await CreateRunAsync(world, "Later open run", caseA);
        await InsertResultAsync(
            world, openRun, openCases[caseA], member,
            Guid.Parse("0192f0a0-0000-7000-8000-000000000110"), 1, "failed", "2026-12-22T10:00:00.000000Z");

        var openSummary = await SummaryAsync(world, openRun);
        openSummary.Status.ShouldBe(HttpStatusCode.OK, openSummary.ErrorMessage);
        openSummary.Text("state").ShouldBe("open");
        AssertOutcomeCounts(openSummary.Body.GetProperty("counts"), 1, 0, 1, 0, 0, 0);
        var afterOpen = await CoverageAsync(world, requirement);
        afterOpen.Status.ShouldBe(HttpStatusCode.OK, afterOpen.ErrorMessage);
        AssertOutcomeCounts(afterOpen.Body.GetProperty("result_counts"), 1, 0, 0, 0, 1, 0);
        Latest(afterOpen, caseA).Id("manual_run_id").ShouldBe(seqRun);
        Refused(await ReportCreateAsync(world, "manual_run", [openRun], ["execution"]), "/selected_ids", "run_not_closed");
        var requirementReport = await BuildReportAsync(world, "requirements", [requirement], ["execution"]);
        AssertReportCounts(Section(requirementReport, "execution"), 1, 0, 0, 0, 1, 0);
        var featureReport = await BuildReportAsync(world, "feature_nodes", [world.ChildNode], ["execution"]);
        AssertReportCounts(Section(featureReport, "execution"), 1, 0, 0, 0, 1, 0);
        TestContext.Current.SendDiagnosticMessage(
            $"coverage-run={seqRun} open-run={openRun} latest=skipped total=1 open=failed");
    }

    [Fact]
    public async Task StatementCount_SummaryAndCoverage_SameAtTenAndFiveHundredCases_CountsMove()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var requirement = await AddRequirementAsync(world, "All bulk cases", item: world.Item);
        var ten = await world.SeedBulkCasesAsync(world.Item, "QAT", 10);
        var (tenRun, _) = await CreateRunAsync(world, "Ten cases", ten);
        (await world.CloseRunAsync(tenRun)).Status.ShouldBe(HttpStatusCode.OK);

        var smallSummary = await MeasureAsync(world, () => SummaryAsync(world, tenRun));
        var smallCoverage = await MeasureAsync(world, () => CoverageAsync(world, requirement));
        smallSummary.Answer.Status.ShouldBe(HttpStatusCode.OK, smallSummary.Answer.ErrorMessage);
        smallCoverage.Answer.Status.ShouldBe(HttpStatusCode.OK, smallCoverage.Answer.ErrorMessage);
        AssertOutcomeCounts(smallSummary.Answer.Body.GetProperty("counts"), 10, 0, 0, 0, 0, 10);
        AssertOutcomeCounts(smallCoverage.Answer.Body.GetProperty("result_counts"), 10, 0, 0, 0, 0, 10);

        var fiveHundred = await world.SeedBulkCasesAsync(world.Item, "QAB", 500);
        var (largeRun, _) = await CreateRunAsync(world, "Five hundred cases", fiveHundred);
        (await world.CloseRunAsync(largeRun)).Status.ShouldBe(HttpStatusCode.OK);

        var largeSummary = await MeasureAsync(world, () => SummaryAsync(world, largeRun));
        var largeCoverage = await MeasureAsync(world, () => CoverageAsync(world, requirement));
        largeSummary.Answer.Status.ShouldBe(HttpStatusCode.OK, largeSummary.Answer.ErrorMessage);
        largeCoverage.Answer.Status.ShouldBe(HttpStatusCode.OK, largeCoverage.Answer.ErrorMessage);
        AssertOutcomeCounts(largeSummary.Answer.Body.GetProperty("counts"), 500, 0, 0, 0, 0, 500);
        AssertOutcomeCounts(largeCoverage.Answer.Body.GetProperty("result_counts"), 510, 0, 0, 0, 0, 510);

        smallSummary.Total.ShouldBe(largeSummary.Total, "run summary statements must not grow from 10 to 500 cases");
        smallCoverage.Total.ShouldBe(largeCoverage.Total, "coverage statements must not grow from 10 to 510 cases");
        smallSummary.DataModel.ShouldBe(1);
        smallCoverage.DataModel.ShouldBe(1);
        largeSummary.DataModel.ShouldBe(1);
        largeCoverage.DataModel.ShouldBe(1);
        TestContext.Current.SendDiagnosticMessage(
            $"summary statements 10={smallSummary.Total} 500={largeSummary.Total}; coverage statements 10={smallCoverage.Total} 510={largeCoverage.Total}");
    }

    [Fact]
    public async Task Coverage_RetiredCaseStaysListed_DeletedCaseLeavesCoverageAndReports_PinnedSummaryKeepsBoth()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var caseA = await world.CreateCaseAsync(world.Item, "Deleted manual case");
        var caseB = await world.CreateCaseAsync(world.Item, "Retired manual case");
        var requirement = await AddRequirementAsync(world, "Lifecycle cases", item: world.Item);
        var (runId, runCases) = await CreateRunAsync(world, "Lifecycle run", caseA, caseB);
        (await AppendAsync(world, runId, runCases[caseA], "passed")).Status.ShouldBe(HttpStatusCode.Created);
        (await AppendAsync(world, runId, runCases[caseB], "failed")).Status.ShouldBe(HttpStatusCode.Created);
        (await world.CloseRunAsync(runId)).Status.ShouldBe(HttpStatusCode.OK);

        await world.ExecuteAsync($"""
            update public.manual_test_case set state = 'retired' where id = '{caseB:D}';
            update public.manual_test_case set deleted_at = now() where id = '{caseA:D}';
            """);

        // Coverage over live cases keeps the retired one and its result, and drops the deleted one.
        var coverage = await CoverageAsync(world, requirement);
        coverage.Status.ShouldBe(HttpStatusCode.OK, coverage.ErrorMessage);
        AssertOutcomeCounts(coverage.Body.GetProperty("result_counts"), 1, 0, 1, 0, 0, 0);
        var listed = coverage.Body.GetProperty("cases").EnumerateArray().ToArray();
        listed.Length.ShouldBe(1);
        listed[0].Id("case_id").ShouldBe(caseB);
        listed[0].Text("state").ShouldBe("retired");
        listed[0].Text("result_availability").ShouldBe("recorded");
        listed[0].GetProperty("latest_result").Text("status").ShouldBe("failed");
        listed[0].GetProperty("latest_result").Id("manual_run_id").ShouldBe(runId);

        var requirementReport = await BuildReportAsync(world, "requirements", [requirement], ["execution"]);
        AssertReportCounts(Section(requirementReport, "execution"), 1, 0, 1, 0, 0, 0);

        // The closed run's summary and manual_run report keep both pinned cases: the frozen run is not rewritten.
        var summary = await SummaryAsync(world, runId);
        summary.Status.ShouldBe(HttpStatusCode.OK, summary.ErrorMessage);
        AssertOutcomeCounts(summary.Body.GetProperty("counts"), 2, 1, 1, 0, 0, 0);
        var manualReport = await BuildReportAsync(world, "manual_run", [runId], ["execution"]);
        AssertReportCounts(Section(manualReport, "execution"), 2, 1, 1, 0, 0, 0);
        TestContext.Current.SendDiagnosticMessage(
            $"coverage-cases=1 summarized-cases=2 deleted={caseA} retired={caseB} run={runId}");
    }

    private static JsonElement Latest(ApiAnswer coverage, Guid caseId) =>
        coverage.Body.GetProperty("cases").EnumerateArray()
            .Single(row => row.Id("case_id") == caseId)
            .GetProperty("latest_result");

    private static async Task InsertResultAsync(
        ManualRunWorld world,
        Guid runId,
        Guid runCaseId,
        Guid membership,
        Guid id,
        int seq,
        string status,
        string executedAtUtc)
    {
        await world.ExecuteAsync($"""
            insert into public.manual_result
              (id, org_id, project_id, manual_run_id, manual_run_case_id, seq, status, executed_by, executed_at)
            values ('{id:D}', '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{runCaseId:D}', {seq},
                    '{status}', '{membership:D}', '{executedAtUtc}'::timestamptz);
            """);
    }

    private static async Task<(ApiAnswer Answer, int Total, int DataModel)> MeasureAsync(
        ManualRunWorld world, Func<Task<ApiAnswer>> call)
    {
        world.Api.Statements.Clear();
        var answer = await call();
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var statements = world.Api.Statements.Snapshot().ToArray();
        return (
            answer,
            statements.Length,
            statements.Count(statement =>
                statement.Contains("public.manual_result", StringComparison.Ordinal)
                && statement.Contains("public.manual_run_case", StringComparison.Ordinal)));
    }
}
