using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml.Linq;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Application.Reports.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using UglyToad.PdfPig;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using static Tenancy.IntegrationTests.ReportTestWorld;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class ReportDownloadTests(PostgresTenancyFixture fixture)
{
    private static readonly string[] ReadPermission = ["authoring:read"];
    private static readonly string[] OtherPermission = ["case:read"];
    private static readonly string[] PlanSection = ["test_plan"];

    [Theory]
    [InlineData("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("pdf", "application/pdf")]
    public async Task Download_PublishedSnapshot_ReturnsAnAttachmentWithSecurityHeaders(string format, string contentType)
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create(title: "Original requirement"));
        var report = await PublishAsync(world, head.RequirementId);

        using var response = await DownloadAsync(world, world.Project, report, format);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        response.Content.Headers.ContentType?.MediaType.ShouldBe(contentType);
        var disposition = response.Content.Headers.ContentDisposition.ShouldNotBeNull();
        disposition.DispositionType.ShouldBe("attachment");
        (disposition.FileNameStar ?? disposition.FileName?.Trim('"')).ShouldBe($"test-report-{report:D}.{format}");
        response.Headers.CacheControl?.NoStore.ShouldBe(true);
        response.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        bytes.Length.ShouldBeGreaterThan(0);
        if (format == "pdf")
        {
            System.Text.Encoding.ASCII.GetString(bytes, 0, 4).ShouldBe("%PDF");
        }
        else
        {
            bytes[0].ShouldBe((byte)'P');
            bytes[1].ShouldBe((byte)'K');
            PackageText(bytes).ShouldContain("Original requirement");
        }
    }

    [Theory]
    [InlineData("exe")]
    [InlineData(null)]
    [InlineData("XLSX")]
    public async Task Download_UnknownMissingOrUppercaseFormat_RefusesAtFormat(string? format)
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create());
        var report = await PublishAsync(world, head.RequirementId);
        using var positive = await DownloadAsync(world, world.Project, report, "xlsx");
        positive.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var response = await DownloadAsync(world, world.Project, report, format);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var error = await ErrorAsync(response);
        error.GetProperty("code").GetString().ShouldBe("request_invalid");
        error.GetProperty("details")[0].GetProperty("path").GetString().ShouldBe("/format");
    }

    [Fact]
    public async Task Download_ReportOfSiblingProjectOrAnotherOrg_IsIdenticalToMissing()
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var own = await world.CreatedAsync(world.Create());
        var ownReport = await PublishAsync(world, own.RequirementId);
        var sibling = await world.CreatedAsync(world.Create(project: world.OtherProject));
        var siblingReport = await PublishAsync(world, sibling.RequirementId, world.OtherProject);
        await using var rival = await RequirementTestWorld.StartAsync(fixture);
        var foreign = await rival.CreatedAsync(rival.Create());
        var foreignReport = await PublishAsync(rival, foreign.RequirementId);
        using var positive = await DownloadAsync(world, world.Project, ownReport, "xlsx");
        positive.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var missing = await DownloadAsync(world, world.Project, Guid.CreateVersion7(), "xlsx");
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var expected = await missing.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        foreach (var report in new[] { siblingReport, foreignReport })
        {
            using var response = await DownloadAsync(world, world.Project, report, "xlsx");
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe(expected);
        }
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("exe")]
    [InlineData(null)]
    public async Task Download_CallerWithoutReadPermission_IsForbiddenBeforeFormatValidation(string? format)
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create());
        var report = await PublishAsync(world, head.RequirementId);
        using var positive = await DownloadAsync(world, world.Project, report, "xlsx", Service(world, world.Project, ReadPermission));
        positive.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var denied = await DownloadAsync(world, world.Project, report, format, Service(world, world.Project, OtherPermission));
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ErrorAsync(denied)).GetProperty("code").GetString().ShouldBe("forbidden");
    }

    [Fact]
    public async Task Download_CredentialNarrowedToSiblingProject_IsForbidden()
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create());
        var report = await PublishAsync(world, head.RequirementId);
        using var positive = await DownloadAsync(world, world.Project, report, "xlsx", Service(world, world.Project, ReadPermission));
        positive.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var denied = await DownloadAsync(world, world.Project, report, "xlsx", Service(world, world.OtherProject, ReadPermission));
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ErrorAsync(denied)).GetProperty("code").GetString().ShouldBe("project_scope_mismatch");
    }

    [Theory]
    [InlineData("xlsx", "en")]
    [InlineData("docx", "en")]
    [InlineData("pdf", "en")]
    [InlineData("xlsx", "vi")]
    [InlineData("docx", "vi")]
    [InlineData("pdf", "vi")]
    public async Task Download_SourceRequirementChanges_OldReportKeepsItsPinnedValues(string format, string language)
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create(title: "Original requirement"));
        var report = await PublishAsync(world, head.RequirementId, language: language);
        using var before = await DownloadAsync(world, world.Project, report, format);
        before.StatusCode.ShouldBe(HttpStatusCode.OK);
        var original = await before.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        var path = $"/v1/projects/{world.Project:D}/authoring/requirements/{head.RequirementId:D}";
        var requirement = await world.Client.SendAsync(HttpMethod.Get, path, Caller(world));
        var changed = await world.Client.SendAsync(HttpMethod.Patch, path, Caller(world),
            new { title = "Changed requirement" }, NewKey(), requirement.ETag);
        changed.Status.ShouldBe(HttpStatusCode.OK, changed.ErrorMessage);

        using var after = await DownloadAsync(world, world.Project, report, format);
        after.StatusCode.ShouldBe(HttpStatusCode.OK);
        var retained = await after.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        ContentText(format, retained).ShouldBe(ContentText(format, original));
        ContentText(format, retained).ShouldContain("Original requirement");
        ContentText(format, retained).ShouldNotContain("Changed requirement");
    }

    [Fact]
    public async Task Download_UnsupportedStoredSchema_ReturnsUnrenderableWithoutPayload()
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create(title: "private snapshot text"));
        var report = await PublishAsync(world, head.RequirementId);
        using var positive = await DownloadAsync(world, world.Project, report, "xlsx");
        positive.StatusCode.ShouldBe(HttpStatusCode.OK);
        var unsupported = Guid.CreateVersion7();
        await fixture.ExecuteAsync(world.Database, $$"""
            insert into public.test_report
                (id, org_id, project_id, job_id, scope_kind, selected_ids, sections, language,
                 schema_version, pinned_versions, payload, content_hash)
            select '{{unsupported:D}}', org_id, project_id, '{{Guid.CreateVersion7():D}}', scope_kind,
                   selected_ids, sections, language, schema_version, pinned_versions,
                   jsonb_set(payload, '{schema_version}', '2'::jsonb), content_hash
              from public.test_report where id = '{{report:D}}';
            """);

        using var response = await DownloadAsync(world, world.Project, unsupported, "xlsx");
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var error = await ErrorAsync(response);
        error.GetProperty("code").GetString().ShouldBe("report_unrenderable");
        error.GetRawText().ShouldNotContain("private snapshot text");
    }

    private static Action<HttpRequestHeaders> Service(RequirementTestWorld world, Guid project, string[] permissions) =>
        TenancyApiFactory.Resolved(serviceOrg: world.Org, serviceProject: project, servicePermissions: permissions);

    private static async Task<HttpResponseMessage> DownloadAsync(
        RequirementTestWorld world, Guid project, Guid report, string? format, Action<HttpRequestHeaders>? caller = null)
    {
        var query = format is null ? string.Empty : $"?format={format}";
        using var request = new HttpRequestMessage(HttpMethod.Get, ReportPath(project, $"/{report:D}/download") + query);
        (caller ?? Caller(world))(request.Headers);
        request.Headers.Add("X-Request-Id", "11111111-1111-4111-8111-111111111111");
        return await world.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<Guid> PublishAsync(RequirementTestWorld world, Guid requirement, Guid? project = null, string language = "en")
    {
        var accepted = await world.Client.SendAsync(HttpMethod.Post, ReportPath(project ?? world.Project), Caller(world), new
        {
            scope_kind = "requirements",
            selected_ids = new[] { requirement },
            sections = PlanSection,
            language,
        }, NewKey());
        accepted.Status.ShouldBe(HttpStatusCode.Accepted, accepted.ErrorMessage);
        var job = accepted.Id("job_id");
        var payload = await QueuedPayloadAsync(world, job, project ?? world.Project);
        var token = TestContext.Current.CancellationToken;
        await using var services = world.Api.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(payload.OrgId, payload.ProjectId, false, token);
        await ActivatorUtilities.CreateInstance<TestReportBuildJob>(services.ServiceProvider).RunAsync(payload, token);
        await scope.CommitAsync(token);
        return await world.Fixture.ScalarAsync<Guid>(world.Database, $"select id from public.test_report where job_id = '{job:D}'");
    }

    private static async Task<JsonElement> ErrorAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return document.RootElement.GetProperty("error").Clone();
    }

    private static string PackageText(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var package = new ZipArchive(stream, ZipArchiveMode.Read);
        return string.Join('\n', package.Entries.Where(entry => entry.FullName.EndsWith(".xml", StringComparison.Ordinal))
            .OrderBy(entry => entry.FullName, StringComparer.Ordinal).Select(entry =>
            {
                using var content = entry.Open();
                return XDocument.Load(content).ToString(SaveOptions.DisableFormatting);
            }));
    }

    /// <summary>The text a reader sees: the page text of a PDF, or the XML parts of an OOXML package.</summary>
    private static string ContentText(string format, byte[] bytes) =>
        format == "pdf" ? PdfText(bytes) : PackageText(bytes);

    private static string PdfText(byte[] bytes)
    {
        using var pdf = PdfDocument.Open(bytes);
        return string.Join('\n', pdf.GetPages().Select(page => page.Text));
    }
}
