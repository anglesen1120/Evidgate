using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Application.Reports.Sections;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.ManualOutcomeTestData;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The manual half of a release-scoped report: the execution counts follow the latest result of each case among the
/// closed manual runs bound to the release, the test cases show the title pinned by the run that gave that result, and
/// a live manual case linked to an automated case that ran for the release is listed without a result.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ReleaseReportManualScopeTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ReleaseReportManualScopeTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task ManualScope_LatestClosedResult_PinnedTitle_AndLinkedLiveCase()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var tenant = ReportTenant.Of(world);
        var release = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-manual", ["api"]);
        var otherRelease = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-other-release", ["api"]);
        var apiRun = await ReleaseReportSeed.SeedRunAsync(world, tenant, "api", 2, ["passed", "failed"]);
        await ReleaseReportSeed.SeedDecisionAsync(
            world, release, await ReleaseReportSeed.SeedPolicyAsync(world, world.Project), "PASS", [],
            [StoredComponent.Judged("api", apiRun, "PASS")], DateTimeOffset.UtcNow);

        var caseA = await world.CreateCaseAsync(world.Item, "Case A first");
        var caseB = await world.CreateCaseAsync(world.Item, "Case B first");
        var caseD = await world.CreateCaseAsync(world.OtherItem, "Case D live");
        await ReleaseReportSeed.LinkAsync(world, world.Project, caseD, apiRun.CaseId(1));

        var first = await CreateBoundRunAsync(world, release, "First closed run", caseA, caseB);
        await AppendResultsAsync(world, first, (caseA, "passed"), (caseB, "blocked"));
        await CloseAsync(world, first.RunId);

        (await EditCaseAsync(world, caseA, "Case A second")).Status.ShouldBe(HttpStatusCode.OK);

        var second = await CreateBoundRunAsync(world, release, "Second closed run", caseA, caseB);
        await AppendResultsAsync(world, second, (caseA, "failed"), (caseB, "skipped"));
        await CloseAsync(world, second.RunId);

        (await EditCaseAsync(world, caseA, "Case A live")).Status.ShouldBe(HttpStatusCode.OK);

        var open = await CreateBoundRunAsync(world, release, "Open run", caseA, caseB);
        await AppendResultsAsync(world, open, (caseA, "passed"), (caseB, "blocked"));

        var elsewhere = await CreateBoundRunAsync(world, otherRelease, "Other release run", caseA);
        await AppendResultsAsync(world, elsewhere, (caseA, "passed"));
        await CloseAsync(world, elsewhere.RunId);

        var report = await ReleaseReportDriver.BuildAsync(world, release, [ReportSectionIds.TestCases, ReportSectionIds.Execution]);
        AssertReportCounts(report.Section(ReportSectionIds.Execution), 3, 0, 1, 0, 1, 1);

        var testCases = report.Section(ReportSectionIds.TestCases);
        var pinned = await PinnedAsync(world, second.RunCases[caseA]);
        pinned.Title.ShouldBe("Case A second");
        CaseRow(testCases, caseA).GetProperty("title").GetString().ShouldBe(pinned.Title);
        CaseRow(testCases, caseA).GetProperty("version_no").GetInt32().ShouldBe(pinned.VersionNo);
        CaseRow(testCases, caseB).GetProperty("title").GetString().ShouldBe("Case B first");
        CaseRow(testCases, caseB).GetProperty("version_no").GetInt32().ShouldBe(2, "create and approve wrote two versions");
        CaseRow(testCases, caseD).GetProperty("title").GetString().ShouldBe("Case D live");
        CaseRow(testCases, caseD).GetProperty("version_no").GetInt32().ShouldBe(2, "the linked live case shows its latest version");
        testCases.GetRawText().ShouldNotContain("Case A live");
    }

    private static async Task<(Guid RunId, Dictionary<Guid, Guid> RunCases)> CreateBoundRunAsync(
        ManualRunWorld world,
        Guid release,
        string name,
        params Guid[] caseIds)
    {
        var (runId, runCases) = await CreateRunAsync(world, name, caseIds);
        var bound = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/release",
            world.As(world.Admin),
            new { release_id = release },
            NewKey());
        bound.Status.ShouldBe(HttpStatusCode.OK, bound.ErrorMessage);
        return (runId, runCases);
    }

    private static async Task AppendResultsAsync(
        ManualRunWorld world,
        (Guid RunId, Dictionary<Guid, Guid> RunCases) run,
        params (Guid CaseId, string Status)[] results)
    {
        foreach (var (caseId, status) in results)
        {
            var appended = await AppendAsync(world, run.RunId, run.RunCases[caseId], status);
            appended.Status.ShouldBe(HttpStatusCode.Created, appended.ErrorMessage);
        }
    }

    private static async Task CloseAsync(ManualRunWorld world, Guid runId)
    {
        var closed = await world.CloseRunAsync(runId);
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
    }

    private static async Task<ApiAnswer> EditCaseAsync(ManualRunWorld world, Guid caseId, string title)
    {
        var version = await world.ScalarAsync<int>(
            $"select version from public.manual_test_case where org_id = '{world.Org:D}' and id = '{caseId:D}'");
        return await world.Client.SendAsync(
            HttpMethod.Patch,
            string.Create(CultureInfo.InvariantCulture, $"/v1/projects/{world.Project:D}/authoring/manual-cases/{caseId:D}"),
            world.As(world.Admin),
            new { title },
            NewKey(),
            "\"" + version.ToString(CultureInfo.InvariantCulture) + "\"");
    }

    private static async Task<(int VersionNo, string Title)> PinnedAsync(ManualRunWorld world, Guid runCaseId)
    {
        var row = await world.ScalarAsync<string>($"""
            select v.version_no::text || '|' || (v.content ->> 'title')
              from public.manual_run_case rc
              join public.authoring_version v
                on v.org_id = rc.org_id and v.project_id = rc.project_id and v.id = rc.authoring_version_id
             where rc.org_id = '{world.Org:D}' and rc.id = '{runCaseId:D}'
            """);
        var parts = row.Split('|');
        return (int.Parse(parts[0], CultureInfo.InvariantCulture), parts[1]);
    }

    private static JsonElement CaseRow(JsonElement testCases, Guid caseId) =>
        testCases.GetProperty("groups").EnumerateArray()
            .SelectMany(group => group.GetProperty("cases").EnumerateArray())
            .Single(item => item.GetProperty("id").GetString() == caseId.ToString("D"));
}
