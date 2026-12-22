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
[Collection(ReportPdfRenderGateTests.Name)]
public sealed class ReportDownloadTests(PostgresTenancyFixture fixture)
{
    // A service token may claim only service-role permissions, so no token can read a report.
    private static readonly string[] OtherPermission = ["run:create"];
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
    [InlineData("pdf")]
    [InlineData("exe")]
    [InlineData(null)]
    public async Task Download_CallerWithoutReadPermission_IsForbiddenBeforeFormatValidation(string? format)
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create());
        var report = await PublishAsync(world, head.RequirementId);
        using var positive = await DownloadAsync(world, world.Project, report, "xlsx");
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
        using var positive = await DownloadAsync(world, world.Project, report, "xlsx",
            TenancyApiFactory.Caller(org: world.Org, user: world.User, project: world.Project));
        positive.StatusCode.ShouldBe(HttpStatusCode.OK);

        // A token can never claim authoring:read, so the handler's own scope check is reached with a narrowed member.
        using var denied = await DownloadAsync(world, world.Project, report, "xlsx",
            TenancyApiFactory.Caller(org: world.Org, user: world.User, project: world.OtherProject));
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
        ContentText(format, retained).ShouldContain(Searchable(format, "Original requirement"));
        ContentText(format, retained).ShouldNotContain(Searchable(format, "Changed requirement"));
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

    [Fact]
    public async Task Download_EmptySectionsSnapshot_IsUnrenderableInEveryFormat()
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create(title: "private empty snapshot"));
        var report = await PublishAsync(world, head.RequirementId);
        using var positive = await DownloadAsync(world, world.Project, report, "xlsx");
        positive.StatusCode.ShouldBe(HttpStatusCode.OK);
        var empty = await InsertVariantAsync(fixture, world, report, "jsonb_set(payload, '{sections}', '[]'::jsonb)");

        foreach (var format in new[] { "xlsx", "docx", "pdf" })
        {
            using var response = await DownloadAsync(world, world.Project, empty, format);
            response.StatusCode.ShouldBe(
                HttpStatusCode.UnprocessableEntity,
                $"{format}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
            var error = await ErrorAsync(response);
            error.GetProperty("code").GetString().ShouldBe("report_unrenderable");
            error.GetRawText().ShouldNotContain("private empty snapshot");
        }
    }

    [Fact]
    public async Task Download_StoredUnsupportedLanguage_IsUnrenderableWithoutPayload()
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create(title: "private language snapshot"));
        var report = await PublishAsync(world, head.RequirementId);
        using var positive = await DownloadAsync(world, world.Project, report, "pdf");
        positive.StatusCode.ShouldBe(HttpStatusCode.OK);
        var unsupported = await InsertVariantAsync(
            fixture, world, report, "jsonb_set(payload, '{language}', '\"fr\"'::jsonb)");

        using var response = await DownloadAsync(world, world.Project, unsupported, "pdf");
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var error = await ErrorAsync(response);
        error.GetProperty("code").GetString().ShouldBe("report_unrenderable");
        error.GetRawText().ShouldNotContain("private language snapshot");
    }

    [Fact]
    public async Task Download_LangQuery_KeepsPinnedLanguageAndSnapshotBytes()
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create(title: "Pinned English requirement"));
        var report = await PublishAsync(world, head.RequirementId, language: "en");
        using var plain = await DownloadAsync(world, world.Project, report, "xlsx");
        plain.StatusCode.ShouldBe(HttpStatusCode.OK);
        var original = await plain.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);

        foreach (var lang in new[] { "vi", "zz", "", "en" })
        {
            using var response = await DownloadQueryAsync(world, world.Project, report, $"?format=xlsx&lang={lang}");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, lang);
            (await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).ShouldBe(original);
        }
    }

    [Fact]
    public async Task Download_UnknownOrDuplicateFormat_RefusesBeforeRevealingExistence()
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create());
        var report = await PublishAsync(world, head.RequirementId);
        using var positive = await DownloadAsync(world, world.Project, report, "xlsx");
        positive.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var missing = await DownloadQueryAsync(world, world.Project, Guid.CreateVersion7(), "?format=exe");
        using var existing = await DownloadQueryAsync(world, world.Project, report, "?format=exe");
        missing.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        existing.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await existing.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldBe(await missing.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        foreach (var query in new[] { "?format=xlsx&format=pdf", "?format=" })
        {
            using var response = await DownloadQueryAsync(world, world.Project, report, query);
            response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, query);
            var detail = (await ErrorAsync(response)).GetProperty("details")[0];
            detail.GetProperty("path").GetString().ShouldBe("/format");
            detail.GetProperty("reason").GetString().ShouldBe("unsupported_format");
        }
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("docx")]
    [InlineData("pdf")]
    public async Task Download_SiblingProjectReport_IsNotFoundLikeMissingInEveryFormat(string format)
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var own = await world.CreatedAsync(world.Create());
        var ownReport = await PublishAsync(world, own.RequirementId);
        var sibling = await world.CreatedAsync(world.Create(project: world.OtherProject));
        var siblingReport = await PublishAsync(world, sibling.RequirementId, world.OtherProject);
        using var positive = await DownloadAsync(world, world.Project, ownReport, format);
        positive.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var missing = await DownloadAsync(world, world.Project, Guid.CreateVersion7(), format);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var expected = await missing.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        using var response = await DownloadAsync(world, world.Project, siblingReport, format);
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe(expected);
    }

    [Fact]
    public async Task Download_StoredCellAtAndOverWorkbookLimit_MapsToOkAndPayloadTooLarge()
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create());
        var report = await PublishAsync(world, head.RequirementId);
        using var positive = await DownloadAsync(world, world.Project, report, "xlsx");
        positive.StatusCode.ShouldBe(HttpStatusCode.OK);
        var atLimit = await InsertVariantAsync(
            fixture, world, report, "jsonb_set(payload, '{sections,0,data,strategy,text}', to_jsonb(repeat('a', 32767)))");
        var overLimit = await InsertVariantAsync(
            fixture, world, report, "jsonb_set(payload, '{sections,0,data,strategy,text}', to_jsonb(repeat('a', 32768)))");

        using var accepted = await DownloadAsync(world, world.Project, atLimit, "xlsx");
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        using var refused = await DownloadAsync(world, world.Project, overLimit, "xlsx");
        refused.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await ErrorAsync(refused)).GetProperty("code").GetString().ShouldBe("payload_too_large");
    }

    [Fact]
    public async Task Download_StoredTextOverPdfCharacterLimit_IsTypedPdfLimitRefusal()
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create());
        var report = await PublishAsync(world, head.RequirementId);
        using var positive = await DownloadAsync(world, world.Project, report, "pdf");
        positive.StatusCode.ShouldBe(HttpStatusCode.OK);
        var overLimit = await InsertVariantAsync(
            fixture, world, report, "jsonb_set(payload, '{sections,0,data,strategy,text}', to_jsonb(repeat('a', 1500001)))");

        using var refused = await DownloadAsync(world, world.Project, overLimit, "pdf");
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var error = await ErrorAsync(refused);
        error.GetProperty("code").GetString().ShouldBe("report_pdf_limit_exceeded");
        error.GetProperty("message").GetString()!.ShouldContain("XLSX or DOCX");
        var detail = error.GetProperty("details")[0];
        detail.GetProperty("reason").GetString().ShouldBe("pdf_characters");
        detail.GetProperty("limit").GetInt64().ShouldBe(1_500_000);
        detail.GetProperty("actual").GetInt64().ShouldBeGreaterThan(1_500_000);

        using var afterRefusal = await DownloadAsync(world, world.Project, report, "pdf");
        afterRefusal.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Download_WhilePdfRenderGateHeld_Is429WithRetryAfterAndNeverQueues()
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create());
        var report = await PublishAsync(world, head.RequirementId);
        using var positive = await DownloadAsync(world, world.Project, report, "pdf");
        positive.StatusCode.ShouldBe(HttpStatusCode.OK);

        var held = ReportPdfRenderGate.TryEnter().ShouldNotBeNull();
        try
        {
            using var busy = await DownloadAsync(world, world.Project, report, "pdf");
            busy.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            busy.Headers.RetryAfter.ShouldNotBeNull();
            (await ErrorAsync(busy)).GetProperty("code").GetString().ShouldBe("rate_limited");
        }
        finally
        {
            held.Dispose();
        }

        using var after = await DownloadAsync(world, world.Project, report, "pdf");
        after.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Download_WhilePdfRenderGateHeld_MissingReportIsBusyBeforeSnapshotRead()
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var held = ReportPdfRenderGate.TryEnter().ShouldNotBeNull();
        try
        {
            using var busy = await DownloadAsync(world, world.Project, Guid.CreateVersion7(), "pdf");
            busy.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            (await ErrorAsync(busy)).GetProperty("code").GetString().ShouldBe("rate_limited");
        }
        finally
        {
            held.Dispose();
        }
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("docx")]
    public async Task Download_WhilePdfRenderGateHeld_OtherFormatsStillSucceed(string format)
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var head = await world.CreatedAsync(world.Create());
        var report = await PublishAsync(world, head.RequirementId);
        var held = ReportPdfRenderGate.TryEnter().ShouldNotBeNull();
        try
        {
            using var response = await DownloadAsync(world, world.Project, report, format);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally
        {
            held.Dispose();
        }
    }

    private static Action<HttpRequestHeaders> Service(RequirementTestWorld world, Guid project, string[] permissions) =>
        TenancyApiFactory.Resolved(serviceOrg: world.Org, serviceProject: project, servicePermissions: permissions);

    private static async Task<HttpResponseMessage> DownloadAsync(
        RequirementTestWorld world, Guid project, Guid report, string? format, Action<HttpRequestHeaders>? caller = null)
    {
        var query = format is null ? string.Empty : $"?format={format}";
        return await DownloadQueryAsync(world, project, report, query, caller);
    }

    private static async Task<HttpResponseMessage> DownloadQueryAsync(
        RequirementTestWorld world, Guid project, Guid report, string query, Action<HttpRequestHeaders>? caller = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReportPath(project, $"/{report:D}/download") + query);
        (caller ?? Caller(world))(request.Headers);
        request.Headers.Add("X-Request-Id", "11111111-1111-4111-8111-111111111111");
        return await world.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<Guid> InsertVariantAsync(
        PostgresTenancyFixture fixture, RequirementTestWorld world, Guid source, string payloadExpression)
    {
        var copy = Guid.CreateVersion7();
        await fixture.ExecuteAsync(world.Database, $$"""
            insert into public.test_report
                (id, org_id, project_id, job_id, scope_kind, selected_ids, sections, language,
                 schema_version, pinned_versions, payload, content_hash)
            select '{{copy:D}}', org_id, project_id, '{{Guid.CreateVersion7():D}}', scope_kind,
                   selected_ids, sections, language, schema_version, pinned_versions,
                   {{payloadExpression}}, content_hash
              from public.test_report where id = '{{source:D}}';
            """);
        return copy;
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

    // PdfPig reports the page's letters without the PDF's word spaces, so a phrase is looked up with all whitespace
    // removed on both sides; XLSX and DOCX text keeps its spaces.
    private static string Searchable(string format, string text) =>
        format == "pdf" ? new string(text.Where(character => !char.IsWhiteSpace(character)).ToArray()) : text;

    /// <summary>The text a reader sees: the page text of a PDF, or the XML parts of an OOXML package.</summary>
    private static string ContentText(string format, byte[] bytes) =>
        format == "pdf" ? Searchable(format, PdfText(bytes)) : PackageText(bytes);

    private static string PdfText(byte[] bytes)
    {
        using var pdf = PdfDocument.Open(bytes);
        return string.Join("\n", pdf.GetPages().Select(page => page.Text));
    }
}
