using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Evidgate.Modules.Evidence.Application.Viewer;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// The trace viewer's domain: one label of 32 hex digits under the base host gets the listed static files, everything
/// else there is a bare 404. The headers are the ones the browser proofs serve, from <c>trace-response.json</c>.
/// </summary>
public sealed partial class ViewerContentHostTests
{
    private const string TraceBase = "traces.viewer-content.test";
    private const string Label = "0198a000000070008000000000000a1f";
    private const string TraceHost = Label + "." + TraceBase;

    [Fact]
    public async Task TraceViewerHost_EveryListedFile_IsServedAsPackagedWithThePinnedHeaders()
    {
        await using var factory = TraceViewer();
        using var client = factory.CreateClient();
        using var pinned = Pinned();
        var files = pinned.RootElement.GetProperty("files").EnumerateArray().Select(file => file.GetString()!).ToList();
        var package = Path.Combine(RepositoryPaths.RepoRoot, "node_modules", "playwright-core");

        typeof(Evidgate.Api.ApiHost).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("trace-viewer/", StringComparison.Ordinal))
            .Select(name => name["trace-viewer".Length..])
            .ShouldBe(files, ignoreOrder: true);

        foreach (var path in files)
        {
            using var response = await SendAsync(client, HttpMethod.Get, TraceHost, path);

            response.StatusCode.ShouldBe(HttpStatusCode.OK, path);
            foreach (var header in pinned.RootElement.GetProperty("headers").EnumerateObject())
            {
                var expected = header.Value.GetString()!
                    .Replace("{content_origin}", "https://" + ContentHost, StringComparison.Ordinal);
                response.Headers.GetValues(header.Name).ShouldHaveSingleItem().ShouldBe(expected, path);
            }

            var viewer = Path.Combine(package, "lib", "vite", "traceViewer");
            var source = path switch
            {
                "/LICENSE" or "/NOTICE" or "/ThirdPartyNotices.txt" => package + path,
                // Ours, which the pages register; it runs the packaged worker, served beside it.
                "/sw.bundle.js" => Path.Combine(RepositoryPaths.RepoRoot, "src", "Evidgate.Api", "Viewer", "trace-sw.js"),
                "/sw.pinned.js" => Path.Combine(viewer, "sw.bundle.js"),
                _ => viewer + path,
            };
            var body = await response.Content.ReadAsByteArrayAsync(Token);
            var packaged = await File.ReadAllBytesAsync(source, Token);
            body.AsSpan().SequenceEqual(packaged).ShouldBeTrue(path);
            response.Content.Headers.ContentLength.ShouldBe(body.Length);
            response.Headers.Contains("Set-Cookie").ShouldBeFalse();
        }
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/uiMode.html")]
    [InlineData("/uiModeTrace.html")]
    [InlineData("/uiMode.CYhuZWit.css")]
    [InlineData("/uiMode.dvQd-psC.js")]
    [InlineData("/INDEX.HTML")]
    [InlineData("/index.html/")]
    [InlineData("/assets")]
    [InlineData("/v1/orgs")]
    [InlineData("/internal/health/live")]
    [InlineData("/openapi/v1.json")]
    public async Task TraceViewerHost_AnyOtherPath_IsABare404(string path)
    {
        await using var factory = TraceViewer();
        using var client = factory.CreateClient();

        using var response = await SendAsync(client, HttpMethod.Get, TraceHost, path);

        AssertBareRefusal(response, HttpStatusCode.NotFound);
    }

    [Theory]
    // The same page: another trace's name, other letter case, the default port spelled out.
    [InlineData("ffffffffffffffffffffffffffffffff." + TraceBase, HttpStatusCode.OK)]
    [InlineData("0198A000000070008000000000000A1F.TRACES.Viewer-Content.TEST", HttpStatusCode.OK)]
    [InlineData(TraceHost + ":443", HttpStatusCode.OK)]
    // Not a viewer name.
    [InlineData(TraceBase, HttpStatusCode.NotFound)]
    [InlineData("a." + TraceHost, HttpStatusCode.NotFound)]
    [InlineData(Label + ".a." + TraceBase, HttpStatusCode.NotFound)]
    [InlineData("0198a000-0000-7000-8000-000000000a1f." + TraceBase, HttpStatusCode.NotFound)]
    [InlineData("0198a000000070008000000000000a1." + TraceBase, HttpStatusCode.NotFound)]
    [InlineData("0198a000000070008000000000000a1ff." + TraceBase, HttpStatusCode.NotFound)]
    [InlineData("0198a000000070008000000000000a1g." + TraceBase, HttpStatusCode.NotFound)]
    [InlineData(TraceHost + ".", HttpStatusCode.NotFound)]
    [InlineData(TraceHost + ":8443", HttpStatusCode.NotFound)]
    [InlineData(TraceHost + ":80", HttpStatusCode.NotFound)]
    public async Task TraceViewerHost_ByTheSpellingOfItsName(string host, HttpStatusCode status)
    {
        await using var factory = TraceViewer();
        using var client = factory.CreateClient();

        using var response = await SendAsync(client, HttpMethod.Get, host, "/index.html");

        if (status == HttpStatusCode.OK)
        {
            response.StatusCode.ShouldBe(status);
            response.Content.Headers.ContentType!.MediaType.ShouldBe("text/html");
        }
        else
        {
            AssertBareRefusal(response, status);
        }
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    public async Task TraceViewerHost_AnotherMethod_Is404(string method)
    {
        await using var factory = TraceViewer();
        using var client = factory.CreateClient();

        using var response = await SendAsync(client, new HttpMethod(method), TraceHost, "/index.html");

        AssertBareRefusal(response, HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(AppHost)]
    [InlineData(ContentHost)]
    [InlineData("localhost")]
    [InlineData(TraceHost + ".evil.test")]
    [InlineData("nottraces.viewer-content.test")]
    public async Task OtherHost_HasNoViewerFile(string host)
    {
        await using var factory = TraceViewer();
        using var client = factory.CreateClient();

        foreach (var path in (string[])["/index.html", "/sw.bundle.js", "/snapshot.html"])
        {
            using var response = await SendAsync(client, HttpMethod.Get, host, path);

            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }
    }

    [Fact]
    public async Task TraceViewerOff_ItsNamesBelongToTheApplication()
    {
        await using var factory = Viewer();
        using var client = factory.CreateClient();

        using var page = await SendAsync(client, HttpMethod.Get, TraceHost, "/index.html");
        using var health = await SendAsync(client, HttpMethod.Get, TraceHost, "/internal/health/live");

        page.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        health.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(TraceHost)]
    [InlineData(AppHost)]
    public async Task TraceViewerPage_TheTokenInItsQuery_ReachesNoLogAndNoSpan(string host)
    {
        var capture = new CapturingLoggerProvider();
        var spans = new List<Activity>();
        await using var factory = TraceViewer(capture, services => services.AddOpenTelemetry()
            .WithTracing(tracing => tracing.AddInMemoryExporter(spans).SetSampler(new AlwaysOnSampler())));
        using var client = factory.CreateClient();
        var artifact = Guid.CreateVersion7();
        var token = factory.Services.GetRequiredService<ViewerTokens>()
            .Issue(Guid.CreateVersion7(), Guid.CreateVersion7(), artifact, "trace");
        var trace = Uri.EscapeDataString($"https://{ContentHost}/{artifact:D}?t={token}");

        using var response = await SendAsync(client, HttpMethod.Get, host, $"/index.html?trace={trace}");

        for (var attempt = 0; attempt < 100 && !spans.Any(span => span.Kind == ActivityKind.Server); attempt++)
        {
            await Task.Delay(50, Token);
        }

        spans.ShouldContain(
            span => span.Kind == ActivityKind.Server, "the request was traced, so an absent token is not an absent span");
        capture.Entries.ShouldNotBeEmpty();
        var stored = capture.Entries.SelectMany(entry => entry.Texts)
            .Concat(spans.SelectMany(span => span.TagObjects
                .Select(tag => tag.Value?.ToString() ?? string.Empty)
                .Append(span.DisplayName)));
        foreach (var text in stored)
        {
            foreach (var secret in token.Split('.'))
            {
                text.ShouldNotContain(secret);
            }
        }
    }

    private static JsonDocument Pinned() => JsonDocument.Parse(File.ReadAllText(
        Path.Combine(RepositoryPaths.RepoRoot, "apps", "web", "e2e", "viewer", "trace-response.json")));

    private static EvidgateApiFactory TraceViewer(
        CapturingLoggerProvider? capture = null, Action<IServiceCollection>? services = null) =>
        Viewer(capture, services, traceOrigin: "https://" + TraceBase);
}
