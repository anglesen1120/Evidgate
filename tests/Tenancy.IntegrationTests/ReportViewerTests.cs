using System.Net;
using System.Text;
using Evidgate.Modules.Evidence.Application.Viewer;
using Evidgate.Modules.Evidence.Domain;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The report and trace viewers against PostgreSQL and a real object store: which artifact gets an address, what the
/// address answers on the content host, and what stops it after it was issued.
/// </summary>
[Trait("Category", "Docker")]
// Alone, because one test reads the heap of the whole process.
[Collection(ExclusiveTenancySuite.Name)]
public sealed partial class ReportViewerTests
{
    private const string Report = "<!doctype html><title>report</title><p>one passed, one failed</p>";

    [Fact]
    public async Task ViewUrl_OfAnHtmlReport_OpensItWithoutAnyCredentialUnderTheFixedHeaders()
    {
        await using var world = await StartAsync();
        var seeded = await world.SeedReportAsync(Encoding.UTF8.GetBytes(Report), ArtifactSensitivity.Sensitive);

        var answer = await world.DownloadUrlAsync(seeded.Id);

        answer.Status.ShouldBe(HttpStatusCode.OK);
        var view = new Uri(answer.Body.GetProperty("view_url").GetString()!);
        view.GetLeftPart(UriPartial.Authority).ShouldBe("https://" + ContentHost);
        view.AbsolutePath.ShouldBe($"/{seeded.Id:D}");
        view.Query.ShouldStartWith("?t=");
        (await world.AuditCountAsync("artifact.download", seeded.Id)).ShouldBe(1);

        using var page = await world.OpenAsync(view);

        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        var fixture = ViewerFixture.Load();
        var body = await page.Content.ReadAsByteArrayAsync(Token);
        body.ShouldBe([.. Encoding.UTF8.GetBytes(fixture.Prefix), .. Encoding.UTF8.GetBytes(Report)]);
        page.Content.Headers.ContentLength.ShouldBe(body.Length);
        page.Content.Headers.ContentType!.ToString().ShouldBe(fixture.Headers["Content-Type"]);
        foreach (var (name, value) in fixture.Headers.Where(header => header.Key != "Content-Type"))
        {
            page.Headers.GetValues(name).ShouldHaveSingleItem()
                .ShouldBe(value.Replace("{app_origin}", "https://" + AppHost, StringComparison.Ordinal), name);
        }

        page.Headers.Contains("Set-Cookie").ShouldBeFalse();
        page.Headers.Contains("Cross-Origin-Opener-Policy").ShouldBeFalse();
        page.Content.Headers.ContentEncoding.ShouldBeEmpty();
        var token = view.Query[3..];
        world.Logs.Entries.ShouldNotBeEmpty();
        world.Logs.Entries.SelectMany(entry => entry.Texts).ShouldAllBe(
            text => !token.Split('.', StringSplitOptions.None).Any(part => text.Contains(part, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(ArtifactKind.RawReport, "text/html; charset=utf-8", "clean", true)]
    [InlineData(ArtifactKind.RawReport, "TEXT/HTML", "pending", true)]
    [InlineData(ArtifactKind.RawReport, "text/html", "flagged", false)]
    [InlineData(ArtifactKind.RawReport, "application/json", "clean", false)]
    [InlineData(ArtifactKind.RawReport, "text/htmlx", "clean", false)]
    [InlineData(ArtifactKind.DomSnapshot, "text/html", "clean", false)]
    public async Task DownloadUrl_AnswersAViewUrlOnlyForAViewableReport(
        string kind, string mediaType, string scanState, bool viewable)
    {
        await using var world = await StartAsync();
        var seeded = await world.SeedReportAsync(
            Encoding.UTF8.GetBytes(Report), ArtifactSensitivity.Normal, kind, mediaType, scanState);

        var answer = await world.DownloadUrlAsync(seeded.Id);

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Body.GetProperty("download_url").GetString().ShouldNotBeNullOrEmpty();
        (answer.Body.GetProperty("view_url").ValueKind == System.Text.Json.JsonValueKind.String).ShouldBe(viewable);
    }

    [Fact]
    public async Task DownloadUrl_WithNoViewerOrigin_AnswersViewUrlNull()
    {
        await using var world = await StartAsync(viewer: false);
        var seeded = await world.SeedReportAsync(Encoding.UTF8.GetBytes(Report), ArtifactSensitivity.Normal);

        var answer = await world.DownloadUrlAsync(seeded.Id);

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Body.GetProperty("view_url").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task DownloadUrl_SensitiveReportWithoutThePermission_AnswersNoAddressAtAll()
    {
        await using var world = await StartAsync();
        var seeded = await world.SeedReportAsync(Encoding.UTF8.GetBytes(Report), ArtifactSensitivity.Sensitive);

        var answer = await world.DownloadUrlAsync(seeded.Id, await world.AddMemberAsync("viewer"));

        answer.Status.ShouldBe(HttpStatusCode.Forbidden);
        answer.ErrorCode.ShouldBe("sensitivity_forbidden");
        answer.Body.GetRawText().ShouldNotContain("view_url");
    }

    [Theory]
    [InlineData("delete from public.artifact where id = '{id}'")]
    [InlineData("update public.artifact set state = 'pending_upload' where id = '{id}'")]
    [InlineData("update public.artifact set state = 'pending_delete' where id = '{id}'")]
    [InlineData("update public.artifact set state = 'deleted' where id = '{id}'")]
    [InlineData("update public.artifact set scan_state = 'flagged' where id = '{id}'")]
    [InlineData("update public.artifact set media_type = 'application/json' where id = '{id}'")]
    [InlineData("update public.artifact set kind = 'dom_snapshot' where id = '{id}'")]
    [InlineData("update public.artifact set bytes = bytes + 1 where id = '{id}'")]
    public async Task Open_AfterTheRowChangedSinceIssuing_IsABare404(string change)
    {
        await using var world = await StartAsync();
        var seeded = await world.SeedReportAsync(Encoding.UTF8.GetBytes(Report), ArtifactSensitivity.Normal);
        var view = await world.ViewUrlAsync(seeded.Id);
        using (var before = await world.OpenAsync(view))
        {
            before.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await world.ChangeAsync(change.Replace("{id}", seeded.Id.ToString("D"), StringComparison.Ordinal));

        using var after = await world.OpenAsync(view);
        after.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await after.Content.ReadAsByteArrayAsync(Token)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Open_AfterTheRowMovedToAnotherScope_IsABare404(bool toAnotherOrganization)
    {
        await using var world = await StartAsync();
        var bytes = Encoding.UTF8.GetBytes(Report);
        var seeded = await world.SeedReportAsync(bytes, ArtifactSensitivity.Normal);
        var view = await world.ViewUrlAsync(seeded.Id);
        using (var before = await world.OpenAsync(view))
        {
            before.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var (org, project) = (world.Org, world.Project);
        if (toAnotherOrganization)
        {
            await world.NewTenantAsync();
        }
        else
        {
            await world.NewProjectAsync();
        }

        var moved = seeded.ObjectKey
            .Replace(org.ToString("D"), world.Org.ToString("D"), StringComparison.Ordinal)
            .Replace(project.ToString("D"), world.Project.ToString("D"), StringComparison.Ordinal);

        // The row, its object and the scope it moved to all exist, so only the scope of the read can refuse.
        await world.PutObjectAsync(moved, bytes);
        await world.ChangeAsync(
            $"update public.artifact set org_id = '{world.Org:D}', project_id = '{world.Project:D}', "
            + $"object_key = '{moved}' where id = '{seeded.Id:D}'");

        using var after = await world.OpenAsync(view);
        after.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Open_AfterTheObjectLeftTheStore_IsABare404()
    {
        await using var world = await StartAsync();
        var seeded = await world.SeedReportAsync(Encoding.UTF8.GetBytes(Report), ArtifactSensitivity.Normal);
        var view = await world.ViewUrlAsync(seeded.Id);

        await world.DeleteObjectAsync(seeded.ObjectKey);

        using var after = await world.OpenAsync(view);
        after.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await after.Content.ReadAsByteArrayAsync(Token)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Open_ATokenOfOneTenant_NeverAnswersAnotherTenantsArtifact()
    {
        await using var world = await StartAsync();
        await using var other = await StartAsync();
        var mine = await world.SeedReportAsync(Encoding.UTF8.GetBytes(Report), ArtifactSensitivity.Normal);
        var theirs = await other.SeedReportAsync(Encoding.UTF8.GetBytes(Report), ArtifactSensitivity.Normal);
        var view = await world.ViewUrlAsync(mine.Id);
        var tokens = world.Host.Services.GetRequiredService<ViewerTokens>();

        // The path swapped under my token, and a token signed for my tenant that names their artifact.
        var swapped = new Uri($"https://{ContentHost}/{theirs.Id:D}{view.Query}");
        var forged = new Uri(
            $"https://{ContentHost}/{theirs.Id:D}?t="
            + tokens.Issue(world.Org, world.Project, theirs.Id, ArtifactKind.RawReport));

        foreach (var address in new[] { swapped, forged })
        {
            using var answer = await world.OpenAsync(address);
            answer.StatusCode.ShouldBe(HttpStatusCode.NotFound, address.AbsolutePath);
        }
    }

    [Theory]
    [InlineData("\uFEFF<!doctype html><p>a UTF-8 byte order mark</p>", "utf-8", HttpStatusCode.OK)]
    [InlineData("<!DOCTYPE html><html><head></head><body>own doctype</body></html>", "utf-8", HttpStatusCode.OK)]
    [InlineData("<p>caf\u00e9 in Latin-1</p>", "latin1", HttpStatusCode.OK)]
    [InlineData("\uFEFF<p>UTF-16 little endian</p>", "utf-16", HttpStatusCode.NotFound)]
    [InlineData("\uFEFF<p>UTF-16 big endian</p>", "utf-16BE", HttpStatusCode.NotFound)]
    public async Task Open_ReportsOfOtherEncodings_ServeTheStoredBytesOrFailClosed(
        string text, string encoding, HttpStatusCode status)
    {
        await using var world = await StartAsync();
        var bytes = Encoding.GetEncoding(encoding).GetBytes(text);
        var seeded = await world.SeedReportAsync(bytes, ArtifactSensitivity.Normal);

        using var page = await world.OpenAsync(await world.ViewUrlAsync(seeded.Id));

        page.StatusCode.ShouldBe(status);
        var body = await page.Content.ReadAsByteArrayAsync(Token);
        if (status == HttpStatusCode.OK)
        {
            body.ShouldBe([.. Encoding.UTF8.GetBytes(ViewerFixture.Load().Prefix), .. bytes]);
        }
        else
        {
            body.ShouldBeEmpty();
        }
    }
}
