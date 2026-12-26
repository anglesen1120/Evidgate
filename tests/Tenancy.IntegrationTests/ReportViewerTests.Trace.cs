using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Modules.Evidence.Application.Viewer;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A stored Playwright trace: its address is the trace viewer on a host name of its own, and the zip behind it is
/// readable across origins by that one viewer only.
/// </summary>
public sealed partial class ReportViewerTests
{
    private const string TraceBase = "traces.viewer-content.test";
    private const string Zip = "application/zip";

    [Fact]
    public async Task ViewUrl_OfATrace_IsItsViewerWithTheContentAddressAndServesTheStoredZip()
    {
        await using var world = await StartAsync();
        var bytes = RandomNumberGenerator.GetBytes(4096);
        var seeded = await world.SeedTraceAsync(bytes, ArtifactSensitivity.Sensitive);

        var view = await world.ViewUrlAsync(seeded.Id);
        var content = ContentOf(view);

        view.GetLeftPart(UriPartial.Path).ShouldBe($"https://{seeded.Id:N}.{TraceBase}/index.html");
        content.GetLeftPart(UriPartial.Path).ShouldBe($"https://{ContentHost}/{seeded.Id:D}");
        (await world.AuditCountAsync("artifact.download", seeded.Id)).ShouldBe(1);
        using (var page = await world.OpenAsync(view))
        {
            page.StatusCode.ShouldBe(HttpStatusCode.OK);
            page.Content.Headers.ContentType!.MediaType.ShouldBe("text/html");
        }

        var viewer = view.GetLeftPart(UriPartial.Authority);
        using var trace = await world.OpenAsync(content, origin: viewer);

        trace.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await trace.Content.ReadAsByteArrayAsync(Token)).ShouldBe(bytes);
        trace.Content.Headers.ContentLength.ShouldBe(bytes.Length);
        using var pinned = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(RepositoryPaths.RepoRoot, "apps", "web", "e2e", "viewer", "trace-response.json"), Token));
        foreach (var header in pinned.RootElement.GetProperty("trace").EnumerateObject())
        {
            var sent = trace.Headers.TryGetValues(header.Name, out var values)
                ? values
                : trace.Content.Headers.GetValues(header.Name);
            string.Join(", ", sent).ShouldBe(
                header.Value.GetString()!.Replace("{viewer_origin}", viewer, StringComparison.Ordinal), header.Name);
        }

        trace.Headers.Contains("Access-Control-Allow-Credentials").ShouldBeFalse();
        trace.Headers.Contains("Set-Cookie").ShouldBeFalse();
    }

    [Fact]
    public async Task Open_ATrace_AllowsOnlyTheViewerItsAddressWasIssuedFor()
    {
        await using var world = await StartAsync();
        var mine = await world.SeedTraceAsync([1, 2, 3], ArtifactSensitivity.Normal);
        var other = await world.SeedTraceAsync([4, 5, 6], ArtifactSensitivity.Normal);
        var view = await world.ViewUrlAsync(mine.Id);
        var content = ContentOf(view);
        var viewer = view.GetLeftPart(UriPartial.Authority);
        string?[] refused =
        [
            (await world.ViewUrlAsync(other.Id)).GetLeftPart(UriPartial.Authority),
            "https://" + AppHost, "https://" + ContentHost, "https://" + TraceBase, "null", "*",
            viewer.ToUpperInvariant(), viewer + ":443", viewer + "/", viewer.Replace("https", "http"),
            viewer + ".evil.test", null,
        ];

        using var allowed = await world.OpenAsync(content, origin: viewer);
        allowed.Headers.GetValues("Access-Control-Allow-Origin").ShouldBe([viewer]);
        foreach (var origin in refused)
        {
            using var answer = await world.OpenAsync(content, origin: origin);

            answer.StatusCode.ShouldBe(HttpStatusCode.OK, origin);
            answer.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse(origin);
        }
    }

    [Fact]
    public async Task Open_AReport_AnswersNoCorsEvenToTheViewerOfItsOwnName()
    {
        await using var world = await StartAsync();
        var seeded = await world.SeedReportAsync("<p>report</p>"u8.ToArray(), ArtifactSensitivity.Normal);

        using var page = await world.OpenAsync(
            await world.ViewUrlAsync(seeded.Id), origin: $"https://{seeded.Id:N}.{TraceBase}");

        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        page.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();
    }

    [Theory]
    [InlineData(ArtifactKind.Trace, Zip, "clean", true)]
    [InlineData(ArtifactKind.Trace, "Application/ZIP", "pending", true)]
    [InlineData(ArtifactKind.Trace, Zip, "flagged", false)]
    [InlineData(ArtifactKind.Trace, "application/octet-stream", "clean", false)]
    [InlineData(ArtifactKind.Trace, "text/html", "clean", false)]
    [InlineData(ArtifactKind.RawReport, Zip, "clean", false)]
    [InlineData(ArtifactKind.Video, Zip, "clean", false)]
    public async Task DownloadUrl_AnswersAViewUrlOnlyForAViewableTrace(
        string kind, string mediaType, string scanState, bool viewable)
    {
        await using var world = await StartAsync();
        var seeded = await world.SeedReportAsync(
            [1, 2, 3], ArtifactSensitivity.Normal, kind, mediaType, scanState);

        var answer = await world.DownloadUrlAsync(seeded.Id);

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Body.GetProperty("download_url").GetString().ShouldNotBeNullOrEmpty();
        (answer.Body.GetProperty("view_url").ValueKind == JsonValueKind.String).ShouldBe(viewable);
    }

    [Fact]
    public async Task DownloadUrl_WithNoTraceOrigin_AnswersViewUrlNullForATraceAndStillOpensReports()
    {
        await using var world = await StartAsync(traces: false);
        var trace = await world.SeedTraceAsync([1, 2, 3], ArtifactSensitivity.Normal);
        var report = await world.SeedReportAsync("<p>report</p>"u8.ToArray(), ArtifactSensitivity.Normal);

        var answer = await world.DownloadUrlAsync(trace.Id);
        using var page = await world.OpenAsync(await world.ViewUrlAsync(report.Id));

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Body.GetProperty("view_url").ValueKind.ShouldBe(JsonValueKind.Null);
        page.StatusCode.ShouldBe(HttpStatusCode.OK);

        // A token signed for the trace is not served either: no viewer may read it.
        var token = world.Host.Services.GetRequiredService<ViewerTokens>()
            .Issue(world.Org, world.Project, trace.Id, ArtifactKind.Trace);
        using var direct = await world.OpenAsync(new Uri($"https://{ContentHost}/{trace.Id:D}?t={token}"));
        direct.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DownloadUrl_SensitiveTraceWithoutThePermission_AnswersNoAddressAtAll()
    {
        await using var world = await StartAsync();
        var seeded = await world.SeedTraceAsync([1, 2, 3], ArtifactSensitivity.Sensitive);

        var answer = await world.DownloadUrlAsync(seeded.Id, await world.AddMemberAsync("viewer"));

        answer.Status.ShouldBe(HttpStatusCode.Forbidden);
        answer.ErrorCode.ShouldBe("sensitivity_forbidden");
        answer.Body.GetRawText().ShouldNotContain("view_url");
    }

    [Theory]
    [InlineData("delete from public.artifact where id = '{id}'")]
    [InlineData("update public.artifact set state = 'pending_delete' where id = '{id}'")]
    [InlineData("update public.artifact set state = 'deleted' where id = '{id}'")]
    [InlineData("update public.artifact set scan_state = 'flagged' where id = '{id}'")]
    [InlineData("update public.artifact set media_type = 'text/html' where id = '{id}'")]
    [InlineData("update public.artifact set kind = 'video' where id = '{id}'")]
    [InlineData("update public.artifact set bytes = bytes + 1 where id = '{id}'")]
    public async Task Open_ATraceAfterTheRowChangedSinceIssuing_IsABare404(string change)
    {
        await using var world = await StartAsync();
        var seeded = await world.SeedTraceAsync([1, 2, 3], ArtifactSensitivity.Normal);
        var view = await world.ViewUrlAsync(seeded.Id);
        var viewer = view.GetLeftPart(UriPartial.Authority);
        using (var before = await world.OpenAsync(ContentOf(view), origin: viewer))
        {
            before.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await world.ChangeAsync(change.Replace("{id}", seeded.Id.ToString("D"), StringComparison.Ordinal));

        using var after = await world.OpenAsync(ContentOf(view), origin: viewer);
        after.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        after.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();
        (await after.Content.ReadAsByteArrayAsync(Token)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Open_ATraceTokenForAnotherFileKindOrganizationOrTime_IsTheSameBare404()
    {
        await using var world = await StartAsync();
        await using var other = await StartAsync();
        var mine = await world.SeedTraceAsync([1, 2, 3], ArtifactSensitivity.Normal);
        var second = await world.SeedTraceAsync([4, 5, 6], ArtifactSensitivity.Normal);
        var theirs = await other.SeedTraceAsync([7, 8, 9], ArtifactSensitivity.Normal);
        var tokens = world.Host.Services.GetRequiredService<ViewerTokens>();
        var past = ActivatorUtilities.CreateInstance<ViewerTokens>(
            world.Host.Services, new FakeTimeProvider(DateTimeOffset.UtcNow - ViewerTokens.Lifetime * 2));
        var good = tokens.Issue(world.Org, world.Project, mine.Id, ArtifactKind.Trace);

        Uri At(Guid artifact, string token) => new($"https://{ContentHost}/{artifact:D}?t={token}");

        using (var control = await world.OpenAsync(At(mine.Id, good)))
        {
            control.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (string Case, Uri Address)[] refused =
        [
            ("another file", At(second.Id, good)),
            ("another kind", At(mine.Id, tokens.Issue(world.Org, world.Project, mine.Id, ArtifactKind.RawReport))),
            ("another organization's file", At(theirs.Id, tokens.Issue(world.Org, world.Project, theirs.Id, ArtifactKind.Trace))),
            ("another organization's claim", At(mine.Id, tokens.Issue(other.Org, other.Project, mine.Id, ArtifactKind.Trace))),
            ("expired", At(mine.Id, past.Issue(world.Org, world.Project, mine.Id, ArtifactKind.Trace))),
        ];
        foreach (var (name, address) in refused)
        {
            using var answer = await world.OpenAsync(address, origin: $"https://{mine.Id:N}.{TraceBase}");

            answer.StatusCode.ShouldBe(HttpStatusCode.NotFound, name);
            answer.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse(name);
            (await answer.Content.ReadAsByteArrayAsync(Token)).ShouldBeEmpty(name);
        }
    }

    /// <summary>The content address a trace's <c>view_url</c> hands to its viewer.</summary>
    private static Uri ContentOf(Uri view)
    {
        view.Query.ShouldStartWith("?trace=");
        return new Uri(Uri.UnescapeDataString(view.Query["?trace=".Length..]));
    }
}
