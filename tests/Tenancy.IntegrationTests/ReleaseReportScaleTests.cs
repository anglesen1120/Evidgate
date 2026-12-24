using System.Net;
using System.Text.Json;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Application.Reports.Sections;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The row cap and the statement budget of a release report: exactly <see cref="TestReportLimits.MaxAutomatedRows"/>
/// planned executions build and one more ends as <c>report_too_large</c>; the build job's SQL statement count does not
/// grow with the number of components, cases or links.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ReleaseReportScaleTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ReleaseReportScaleTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task AutomatedResults_AtRowLimit_Builds_AndOneOver_IsTooLarge()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var tenant = ReportTenant.Of(world);
        var limit = TestReportLimits.MaxAutomatedRows;
        var atLimitRun = await ReleaseReportSeed.SeedRunAsync(world, tenant, "limit", limit);
        var atLimitRelease = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-limit", ["api"]);
        await SeedPassDecisionAsync(world, atLimitRelease, ["api"], [atLimitRun]);

        var report = await ReleaseReportDriver.BuildAsync(world, atLimitRelease, ReleaseReportDriver.AutomatedSections);
        var api = report.AutomatedResults.GetProperty("components").EnumerateArray().Single();
        api.GetProperty("total_cases").GetInt32().ShouldBe(limit);
        var counts = api.GetProperty("counts").EnumerateArray().ToDictionary(
            row => row.GetProperty("key").GetString()!, row => row.GetProperty("count").GetInt32());
        counts["passed"].ShouldBe(limit);
        (await ReleaseReportSeed.DirectCountsAsync(world, atLimitRun.RunId)).Values.Sum().ShouldBe(limit);

        var overRun = await ReleaseReportSeed.SeedRunAsync(world, tenant, "over", limit + 1);
        var overRelease = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-over", ["api"]);
        await SeedPassDecisionAsync(world, overRelease, ["api"], [overRun]);
        var created = await ReleaseReportDriver.CreateReleaseAsync(world, [overRelease]);
        created.Status.ShouldBe(HttpStatusCode.Accepted, created.ErrorMessage);
        var jobId = created.Id("job_id");
        var payload = await ReleaseReportDriver.PayloadAsync(world, jobId);

        var failure = await Should.ThrowAsync<ReportBuildException>(() => ReleaseReportDriver.RunJobAsync(world, payload));
        failure.Message.ShouldStartWith(ReportBuildException.TooLarge + ":");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.test_report where org_id = '{world.Org:D}' and job_id = '{jobId:D}'")).ShouldBe(0);

        var dto = TestReportJobStates.Map(jobId, new TestReportJobTaskRow
        {
            Dispatched = true,
            TaskState = "dead",
            LastError = "Evidgate.Modules.Authoring.Application.Reports.ReportBuildException: " + failure.Message,
        });
        dto.State.ShouldBe(TestReportJobStates.Failed);
        dto.FailureReason.ShouldBe(ReportBuildException.TooLarge);
    }

    [Fact]
    public async Task BuildJob_StatementCount_IsTheSameForSmallAndLargeReleases()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var tenant = ReportTenant.Of(world);

        var smallRelease = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-small", ["api", "web"]);
        var smallRuns = new[]
        {
            await ReleaseReportSeed.SeedRunAsync(world, tenant, "small-api", 2, ["passed", "failed"]),
            await ReleaseReportSeed.SeedRunAsync(world, tenant, "small-web", 1, ["passed"]),
        };
        await SeedPassDecisionAsync(world, smallRelease, ["api", "web"], smallRuns);
        var smallManuals = await world.SeedBulkCasesAsync(world.Item, "SMALL", 1);
        await ReleaseReportSeed.LinkAsync(world, world.Project, smallManuals[0], smallRuns[0].CaseId(1));

        var largeRelease = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-large", Enumerable.Range(0, 8).Select(index => $"comp{index}").ToArray());
        int[] sizes = [8, 8, 8, 8, 7, 7, 7, 7];
        var largeRuns = new List<SeededRun>();
        for (var index = 0; index < sizes.Length; index++)
        {
            largeRuns.Add(await ReleaseReportSeed.SeedRunAsync(
                world, tenant, $"large-{index}", sizes[index], Enumerable.Repeat(index % 2 == 0 ? "passed" : "failed", sizes[index]).ToArray()));
        }

        await SeedPassDecisionAsync(world, largeRelease, [.. Enumerable.Range(0, 8).Select(index => $"comp{index}")], largeRuns);
        largeRuns.Sum(run => run.Cases).ShouldBe(60);
        var largeManuals = await world.SeedBulkCasesAsync(world.Item, "LARGE", 40);
        var automatedCases = largeRuns.SelectMany(run => Enumerable.Range(1, run.Cases).Select(run.CaseId)).Take(40).ToList();
        automatedCases.Count.ShouldBe(40);
        for (var index = 0; index < 40; index++)
        {
            await ReleaseReportSeed.LinkAsync(world, world.Project, largeManuals[index], automatedCases[index]);
        }

        var small = await StatementCountAsync(world, smallRelease);
        var large = await StatementCountAsync(world, largeRelease);
        small.ShouldBeGreaterThan(0);
        large.ShouldBe(small);
    }

    private static async Task SeedPassDecisionAsync(
        ManualRunWorld world,
        Guid release,
        IReadOnlyList<string> componentKeys,
        IReadOnlyList<SeededRun> runs)
    {
        var components = componentKeys
            .Select((key, index) => StoredComponent.Judged(key, runs[index], "PASS"))
            .ToArray();
        await ReleaseReportSeed.SeedDecisionAsync(
            world, release, await ReleaseReportSeed.SeedPolicyAsync(world, world.Project), "PASS", [], components, DateTimeOffset.UtcNow);
    }

    private static async Task<int> StatementCountAsync(ManualRunWorld world, Guid release)
    {
        var created = await ReleaseReportDriver.CreateReleaseAsync(world, [release]);
        created.Status.ShouldBe(HttpStatusCode.Accepted, created.ErrorMessage);
        var payload = await ReleaseReportDriver.PayloadAsync(world, created.Id("job_id"));
        world.Api.Statements.Clear();
        await ReleaseReportDriver.RunJobAsync(world, payload);
        return world.Api.Statements.Snapshot().Count(statement => statement.Contains("public.", StringComparison.Ordinal));
    }
}
