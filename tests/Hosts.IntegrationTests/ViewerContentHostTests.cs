using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Evidgate.Api.Management;
using Evidgate.Modules.Evidence.Application.Viewer;
using Evidgate.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// The two surfaces of one Api process: the content host answers the report route and nothing else, every other host
/// answers everything but the report route. No database: a valid address gets as far as the row read, which fails.
/// </summary>
public sealed partial class ViewerContentHostTests
{
    private const string ContentHost = "reports.viewer-content.test";
    private const string AppHost = "app.evidgate.test";

    // Nothing listens here, so the row read of a valid address fails fast. No credential: the secret scan.
    private const string DeadConnectionString =
        "Host=127.0.0.1;Port=1;Username=evidgate_app;Database=evidgate;Timeout=2";

    private static readonly string Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(ContentHost)]
    [InlineData("REPORTS.Viewer-Content.TEST")]
    [InlineData(ContentHost + ".")]
    [InlineData(ContentHost + ":443")]
    public async Task ContentHost_InAnySpelling_AnswersOnlyTheReportRoute(string host)
    {
        await using var factory = Viewer();
        using var client = factory.CreateClient();
        var artifact = Guid.CreateVersion7();

        using var health = await SendAsync(client, HttpMethod.Get, host, "/internal/health/live");
        using var report = await SendAsync(client, HttpMethod.Get, host, Address(factory, artifact));

        AssertBareRefusal(health, HttpStatusCode.NotFound);
        // The address reached the row read: with no database that is an outage, never a page.
        AssertBareRefusal(report, HttpStatusCode.ServiceUnavailable);
        report.Headers.RetryAfter.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(ContentHost + ":8443")]
    [InlineData(ContentHost + ":80")]
    public async Task ContentHost_WithAnotherPort_AnswersNothing(string host)
    {
        await using var factory = Viewer();
        using var client = factory.CreateClient();

        using var health = await SendAsync(client, HttpMethod.Get, host, "/internal/health/live");
        using var report = await SendAsync(client, HttpMethod.Get, host, Address(factory, Guid.CreateVersion7()));

        AssertBareRefusal(health, HttpStatusCode.NotFound);
        AssertBareRefusal(report, HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(AppHost)]
    [InlineData("localhost")]
    [InlineData("evil.test")]
    [InlineData("sub." + ContentHost)]
    [InlineData(ContentHost + ".evil.test")]
    public async Task OtherHost_HasNoReportRoute(string host)
    {
        await using var factory = Viewer();
        using var client = factory.CreateClient();

        using var health = await SendAsync(client, HttpMethod.Get, host, "/internal/health/live");
        using var report = await SendAsync(client, HttpMethod.Get, host, Address(factory, Guid.CreateVersion7()));

        health.StatusCode.ShouldBe(HttpStatusCode.OK);
        report.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        report.Content.Headers.ContentType?.MediaType.ShouldBe("application/json");
    }

    [Fact]
    public async Task ContentHost_EveryMappedRouteAndMethod_IsABare404()
    {
        await using var factory = Viewer();
        using var client = factory.CreateClient();
        // A management-only route is refused by the listener split before the viewer sees the request, with the
        // same envelope every public host gives.
        var routes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Select(method => (
                    method,
                    path: "/" + Parameter().Replace(
                        endpoint.RoutePattern.RawText!.TrimStart('/'), Guid.CreateVersion7().ToString()),
                    bare: endpoint.Metadata.GetMetadata<ManagementSurfaceMetadata>() is not { PublicToo: false })))
            .Concat([("GET", "/", true), ("GET", "/favicon.ico", true), ("GET", "/index.html", true),
                ("GET", "/openapi/v1.json", true), ("OPTIONS", "/v1/orgs", true)])
            .ToList();
        routes.Count.ShouldBeGreaterThan(100);

        foreach (var (method, path, bare) in routes)
        {
            using var response = await SendAsync(client, new HttpMethod(method), ContentHost, path);

            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, $"{method} {path}");
            if (bare)
            {
                (await response.Content.ReadAsByteArrayAsync(Token)).ShouldBeEmpty($"{method} {path}");
            }
        }
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    public async Task ContentHost_ReportRouteWithAnotherMethod_Is404(string method)
    {
        await using var factory = Viewer();
        using var client = factory.CreateClient();

        using var response = await SendAsync(
            client, new HttpMethod(method), ContentHost, Address(factory, Guid.CreateVersion7()));

        AssertBareRefusal(response, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ContentHost_CredentialsAndOrigin_AreNeitherReadNorAnswered()
    {
        await using var factory = Viewer();
        using var client = factory.CreateClient();
        using var request = Request(HttpMethod.Get, ContentHost, "/v1/orgs");
        request.Headers.Add("Cookie", "__Host-evidgate_session=anything");
        request.Headers.Add("Authorization", "Bearer anything");
        request.Headers.Add("Origin", "https://" + AppHost);

        using var response = await client.SendAsync(request, Token);

        AssertBareRefusal(response, HttpStatusCode.NotFound);
        response.Headers.Contains("Set-Cookie").ShouldBeFalse();
        response.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();
    }

    [Fact]
    public async Task ContentHost_EveryBadAddress_IsTheSameBare404()
    {
        await using var factory = Viewer();
        using var client = factory.CreateClient();
        var artifact = Guid.CreateVersion7();
        var address = Address(factory, artifact);
        var token = address[(address.IndexOf("?t=", StringComparison.Ordinal) + 3)..];
        string[] bad =
        [
            $"/{artifact:D}", $"/{artifact:D}?t=", $"/{artifact:D}?t=x.y", $"/{artifact:D}?t={token[..^2]}",
            // Claims whose property name is a lone surrogate escape.
            $"/{artifact:D}?t=eyJcdWQ4MDAiOjF9.x",
            $"/{artifact:D}?t={token}&t={token}", $"/{Guid.CreateVersion7():D}?t={token}",
            $"/{artifact:N}?t={token}", $"/{artifact:D}/?t={token}", $"/{artifact:D}/x?t={token}",
        ];
        var answers = new List<string>();

        foreach (var path in bad)
        {
            using var response = await SendAsync(client, HttpMethod.Get, ContentHost, path);

            AssertBareRefusal(response, HttpStatusCode.NotFound);
            answers.Add(string.Join(';', response.Headers.Concat(response.Content.Headers)
                .Where(header => !header.Key.Equals("X-Request-ID", StringComparison.OrdinalIgnoreCase))
                .Select(header => $"{header.Key}={string.Join(',', header.Value)}")
                .Order(StringComparer.Ordinal)));
        }

        answers.Distinct().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ViewerOff_NoHostAnswersTheReportRoute()
    {
        await using var factory = new EvidgateApiFactory(DeadConnectionString);
        using var client = factory.CreateClient();

        using var health = await SendAsync(client, HttpMethod.Get, ContentHost, "/internal/health/live");
        using var report = await SendAsync(client, HttpMethod.Get, ContentHost, $"/{Guid.CreateVersion7():D}?t=x.y");

        health.StatusCode.ShouldBe(HttpStatusCode.OK);
        report.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(ContentHost)]
    [InlineData(AppHost)]
    public async Task AnyHost_TheToken_ReachesNoLogAndNoSpan(string host)
    {
        var capture = new CapturingLoggerProvider();
        var spans = new List<Activity>();
        await using var factory = Viewer(capture, services => services.AddOpenTelemetry()
            .WithTracing(tracing => tracing.AddInMemoryExporter(spans).SetSampler(new AlwaysOnSampler())));
        using var client = factory.CreateClient();
        var address = Address(factory, Guid.CreateVersion7());
        var token = address[(address.IndexOf("?t=", StringComparison.Ordinal) + 3)..];
        var tags = new ConcurrentQueue<string>();
        using var meters = ListenToTags(tags);

        using var response = await SendAsync(client, HttpMethod.Get, host, address);

        // The server span ends after the response is complete.
        for (var attempt = 0; attempt < 100 && !spans.Any(span => span.Kind == ActivityKind.Server); attempt++)
        {
            await Task.Delay(50, Token);
        }

        spans.ShouldContain(
            span => span.Kind == ActivityKind.Server, "the request was traced, so an absent token is not an absent span");
        capture.Entries.ShouldNotBeEmpty();
        if (host == ContentHost)
        {
            // The line of this very request: the row read behind the valid address failed.
            capture.Entries.ShouldContain(entry => entry.EventId.Id == 1260);
        }

        tags.ShouldNotBeEmpty("the request was measured, so an absent token is not an absent metric");
        var secrets = token.Split('.');
        var stored = capture.Entries.SelectMany(entry => entry.Texts)
            .Concat(spans.SelectMany(span => span.TagObjects
                .Select(tag => tag.Value?.ToString() ?? string.Empty)
                .Concat(span.Events.SelectMany(e => e.Tags).Select(tag => tag.Value?.ToString() ?? string.Empty))
                .Append(span.DisplayName)
                .Append(span.StatusDescription ?? string.Empty)))
            .Append(await response.Content.ReadAsStringAsync(Token))
            .Concat(tags);
        foreach (var text in stored)
        {
            text.ShouldNotContain(secrets[0]);
            text.ShouldNotContain(secrets[1]);
        }
    }

    [Fact]
    public async Task ContentHost_AnOversizedBodyToAnApplicationRoute_IsTheBare404()
    {
        await using var factory = Viewer();
        using var client = factory.CreateClient();
        using var request = Request(HttpMethod.Post, ContentHost, "/v1/webhooks/email-provider");
        request.Content = new ByteArrayContent(new byte[128 * 1024]);

        using var response = await client.SendAsync(request, Token);

        AssertBareRefusal(response, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ContentHost_PastTheAddressBudget_Is429WithTheStrictPolicy()
    {
        await using var factory = Viewer(permits: 1);
        using var client = factory.CreateClient();
        var address = $"/{Guid.CreateVersion7():D}?t=x.y";
        using var first = await SendAsync(client, HttpMethod.Get, ContentHost, address);

        using var second = await SendAsync(client, HttpMethod.Get, ContentHost, address);

        AssertBareRefusal(first, HttpStatusCode.NotFound);
        AssertBareRefusal(second, HttpStatusCode.TooManyRequests);
        second.Headers.RetryAfter.ShouldNotBeNull();
    }

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex Parameter();

    /// <summary>Every tag of every measurement taken while the listener lives, as <c>key=value</c>.</summary>
    private static MeterListener ListenToTags(ConcurrentQueue<string> tags)
    {
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meters) => meters.EnableMeasurementEvents(instrument),
        };
        void Record(ReadOnlySpan<KeyValuePair<string, object?>> measured)
        {
            foreach (var tag in measured)
            {
                tags.Enqueue($"{tag.Key}={tag.Value}");
            }
        }

        listener.SetMeasurementEventCallback<double>((_, _, measured, _) => Record(measured));
        listener.SetMeasurementEventCallback<long>((_, _, measured, _) => Record(measured));
        listener.SetMeasurementEventCallback<int>((_, _, measured, _) => Record(measured));
        listener.Start();

        return listener;
    }

    private static EvidgateApiFactory Viewer(
        CapturingLoggerProvider? capture = null,
        Action<IServiceCollection>? services = null,
        int permits = 1000,
        string? traceOrigin = null) =>
        new(
            DeadConnectionString,
            capture,
            services,
            extraConfiguration: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["EVIDGATE:Viewer:ContentOrigin"] = "https://" + ContentHost,
                ["EVIDGATE:Viewer:AppOrigin"] = "https://" + AppHost,
                ["EVIDGATE:Viewer:TraceOrigin"] = traceOrigin,
                ["EVIDGATE:VIEWER:KEY"] = Key,
                ["EVIDGATE:Api:Ingress:AnonymousPermits"] = $"{permits}",
                ["Logging:LogLevel:Default"] = "Trace",
            });

    private static string Address(EvidgateApiFactory factory, Guid artifact)
    {
        var token = factory.Services.GetRequiredService<ViewerTokens>()
            .Issue(Guid.CreateVersion7(), Guid.CreateVersion7(), artifact, "raw_report");

        return $"/{artifact:D}?t={token}";
    }

    private static HttpRequestMessage Request(HttpMethod method, string host, string path)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Host = host;
        return request;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string host, string path)
    {
        using var request = Request(method, host, path);
        return await client.SendAsync(request, Token);
    }

    private static void AssertBareRefusal(HttpResponseMessage response, HttpStatusCode status)
    {
        response.StatusCode.ShouldBe(status);
        response.Content.Headers.ContentLength.ShouldBe(0);
        response.Headers.GetValues("Content-Security-Policy").ShouldHaveSingleItem()
            .ShouldBe("sandbox; default-src 'none'; frame-ancestors 'none'");
        response.Headers.GetValues("Referrer-Policy").ShouldHaveSingleItem().ShouldBe("no-referrer");
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }
}
