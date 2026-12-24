using System.Net;
using System.Text.Json;
using Evidgate.Modules.Authoring.Application.Reports.Sections;
using Shouldly;
using UglyToad.PdfPig;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A published release report is an immutable snapshot: new attempts, a new stored decision, a new link and an edited
/// requirement leave the stored payload, its hash, the GET body and the rendered downloads unchanged. A new report
/// built afterwards shows the new state.
/// </summary>
[Trait("Category", "Docker")]
[Collection(ReportPdfRenderGateTests.Name)]
public sealed class ReleaseReportImmutabilityTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ReleaseReportImmutabilityTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task PublishedReport_StaysUnchanged_AfterAttemptDecisionLinkAndRequirementEdit()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var tenant = ReportTenant.Of(world);
        var release = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-snapshot", ["api"]);
        var run = await ReleaseReportSeed.SeedRunAsync(world, tenant, "checkout", 2, ["passed", "failed"]);
        var firstManual = await world.CreateCaseAsync(world.Item, "Pay by card");
        var firstRequirement = await ReleaseReportSeed.SeedRequirementAsync(world, world.Project, "First requirement", firstManual);
        await ReleaseReportSeed.LinkAsync(world, world.Project, firstManual, run.CaseId(1));
        var decision = await ReleaseReportSeed.SeedDecisionAsync(
            world, release, await ReleaseReportSeed.SeedPolicyAsync(world, world.Project), "FAIL", ["component_failed"],
            [new StoredComponent("api", run.RunId, run.Revision, "evaluated", "FAIL", ["component_failed"])], DateTimeOffset.UtcNow);

        var report = await ReleaseReportDriver.BuildAsync(world, release, ReleaseReportDriver.AllSections);
        var originalPayload = report.Payload.GetRawText();
        var originalDetail = await DetailBytesAsync(world, report.ReportId);
        using var xlsx = await ReleaseReportDriver.DownloadAsync(world, report.ReportId, "xlsx");
        using var docx = await ReleaseReportDriver.DownloadAsync(world, report.ReportId, "docx");
        using var pdf = await ReleaseReportDriver.DownloadAsync(world, report.ReportId, "pdf");
        var originalXlsx = await xlsx.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        var originalDocx = await docx.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        var originalPdf = await pdf.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);

        await ReleaseReportSeed.AddAttemptAsync(world, run, 2, 2, "passed");
        await AssertUnchangedAsync(world, report, originalPayload, originalDetail);

        var beforeRevision = await ReleaseReportDriver.BuildAsync(world, release, ReleaseReportDriver.AutomatedSections);
        var staleApi = beforeRevision.AutomatedResults.GetProperty("components").EnumerateArray().Single();
        staleApi.GetProperty("run").GetProperty("evidence_revision").GetInt32().ShouldBe(1);
        var staleCases = staleApi.GetProperty("groups").EnumerateArray().SelectMany(group => group.GetProperty("cases").EnumerateArray());
        staleCases.Single(item => item.GetProperty("name").GetString() == run.Name(2)).GetProperty("outcome").GetString().ShouldBe("failed");

        var revision = await ReleaseReportSeed.AddRevisionAsync(world, run.RunId, TimeSpan.FromSeconds(3));
        revision.ShouldBe(2);
        var newDecision = await ReleaseReportSeed.SeedDecisionAsync(
            world, release, await ReleaseReportSeed.SeedPolicyAsync(world, world.Project), "PASS", [],
            [new StoredComponent("api", run.RunId, revision, "evaluated", "PASS", [])], DateTimeOffset.UtcNow.AddMinutes(1));
        await AssertUnchangedAsync(world, report, originalPayload, originalDetail);

        var secondManual = await world.CreateCaseAsync(world.Item, "See order summary");
        var secondRequirement = await ReleaseReportSeed.SeedRequirementAsync(world, world.Project, "Second requirement", secondManual);
        await ReleaseReportSeed.LinkAsync(world, world.Project, secondManual, run.CaseId(2));
        await AssertUnchangedAsync(world, report, originalPayload, originalDetail);

        await world.ExecuteAsync($"update public.requirement set title = 'Edited requirement title' where org_id = '{world.Org:D}' and id = '{firstRequirement:D}'");
        await AssertUnchangedAsync(world, report, originalPayload, originalDetail);

        using var afterXlsx = await ReleaseReportDriver.DownloadAsync(world, report.ReportId, "xlsx");
        using var afterDocx = await ReleaseReportDriver.DownloadAsync(world, report.ReportId, "docx");
        using var afterPdf = await ReleaseReportDriver.DownloadAsync(world, report.ReportId, "pdf");
        (await afterXlsx.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).ShouldBe(originalXlsx);
        (await afterDocx.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).ShouldBe(originalDocx);
        PdfText(await afterPdf.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).ShouldBe(PdfText(originalPdf));

        var rebuilt = await ReleaseReportDriver.BuildAsync(world, release, ReleaseReportDriver.AllSections);
        var execution = rebuilt.Section(ReportSectionIds.Execution).GetProperty("release_decision");
        execution.GetProperty("decision").GetString().ShouldBe("PASS");
        execution.GetProperty("decision_id").GetString().ShouldBe(newDecision.ToString("D"));

        var api = rebuilt.AutomatedResults.GetProperty("components").EnumerateArray().Single();
        api.GetProperty("run").GetProperty("evidence_revision").GetInt32().ShouldBe(2);
        api.GetProperty("run").GetProperty("decision").GetString().ShouldBe("PASS");
        api.GetProperty("total_cases").GetInt32().ShouldBe(2);
        var counts = api.GetProperty("counts").EnumerateArray().ToDictionary(
            row => row.GetProperty("key").GetString()!, row => row.GetProperty("count").GetInt32());
        counts["passed"].ShouldBe(1);
        counts["flaky"].ShouldBe(1);
        var groups = api.GetProperty("groups").EnumerateArray().ToList();
        groups.Single(group => group.GetProperty("requirement").GetProperty("id").GetString() == firstRequirement.ToString("D"))
            .GetProperty("requirement").GetProperty("title").GetString().ShouldBe("Edited requirement title");
        groups.Single(group => group.GetProperty("requirement").GetProperty("id").GetString() == secondRequirement.ToString("D"))
            .GetProperty("cases").EnumerateArray().Single().GetProperty("outcome").GetString().ShouldBe("flaky");

        await AssertUnchangedAsync(world, report, originalPayload, originalDetail);
    }

    private static async Task AssertUnchangedAsync(
        ManualRunWorld world,
        BuiltReport report,
        string originalPayload,
        byte[] originalDetail)
    {
        var detail = await ReleaseReportDriver.GetDetailAsync(world, report.ReportId);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        detail.Body.GetProperty("payload").GetRawText().ShouldBe(originalPayload);
        detail.Body.GetProperty("content_hash").GetString().ShouldBe(report.ContentHash);
        (await DetailBytesAsync(world, report.ReportId)).ShouldBe(originalDetail);
    }

    private static async Task<byte[]> DetailBytesAsync(ManualRunWorld world, Guid reportId)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, ReleaseReportDriver.ReportPath(world.Project, $"/{reportId:D}"));
        world.As(world.Admin)(request.Headers);
        using var response = await world.Client.SendAsync(request, TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
    }

    private static string PdfText(byte[] bytes)
    {
        using var pdf = PdfDocument.Open(bytes);
        return string.Join("\n", pdf.GetPages().Select(page => page.Text));
    }
}
