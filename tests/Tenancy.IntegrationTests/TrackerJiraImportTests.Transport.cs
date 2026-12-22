using System.Collections.Concurrent;
using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class TrackerJiraImportTests
{
    private const string CanaryProject = "CANARYPROJECT";
    private const string ControlUrl = "https://control.test/probe?marker=ordinary-client";
    private const string CanaryTitle = "CANARY-TITLE";
    private const string CanaryBody = "CANARY-BODY";
    private const string TraceMarker = "control-trace-line";
    private const string IssueWithCanaries = """
        {"isLast":true,"issues":[{"id":"10001","key":"CANARYPROJECT-1","fields":{
          "summary":"CANARY-TITLE","issuetype":{"name":"Story","hierarchyLevel":0},
          "description":{"type":"doc","version":1,"content":[{"type":"paragraph","content":[{"type":"text","text":"CANARY-BODY"}]}]}}}]}
        """;

    [Fact]
    public async Task FetchPage_ConnectionCutMidBody_IsUnavailableRatherThanUnhandled()
    {
        using var rig = new Rig(request => request.RequestUri?.AbsolutePath == ResourcesPath
            ? Json(Fixture("accessible-resources.json"))
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MidBodyFailureStream()) });

        var result = await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        result.ShouldBe(new ImportPageResult.Failed("unavailable"));
    }

    [Fact]
    public async Task FetchPage_SameRouteWithoutTheCut_ReturnsAPage()
    {
        using var rig = Rig.Serving("{\"issues\":[],\"isLast\":true}");

        (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();
    }

    [Fact]
    public async Task ImportClient_LogsNoRequestDetails_WhileAnOrdinaryClientLogsItsUrl()
    {
        var logs = new CapturingLoggerProvider();
        using var importInner = new StubHandler(request => request.RequestUri?.AbsolutePath == ResourcesPath
            ? Json(Fixture("accessible-resources.json"))
            : Json(IssueWithCanaries));
        using var controlInner = new StubHandler(_ => Json("{}"));
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddJiraImportClient();
        services.Configure<HttpClientFactoryOptions>(nameof(JiraImportSource), options =>
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = importInner));
        services.AddHttpClient("control").ConfigurePrimaryHttpMessageHandler(() => controlInner);
        using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<JiraImportSource>()
            .FetchPageAsync(Token, Filter(project: CanaryProject), null, TestContext.Current.CancellationToken);
        using var control = provider.GetRequiredService<IHttpClientFactory>().CreateClient("control");
        await control.GetAsync(ControlUrl, TestContext.Current.CancellationToken);

        provider.GetRequiredService<ILoggerFactory>().CreateLogger("control").Log(
            LogLevel.Trace, default, TraceMarker, null, static (text, _) => text);

        // The canaries really were in this request and this answer.
        var issue = result.ShouldBeOfType<ImportPageResult.Page>().Issues.ShouldHaveSingleItem();
        issue.Title.ShouldBe(CanaryTitle);
        issue.Body.ShouldContain(CanaryBody);

        var lines = logs.Lines;
        lines.ShouldContain(line => line.Contains(TraceMarker, StringComparison.Ordinal));
        // The default loggers redact the query, so the import client's proof is that not even its host is logged.
        lines.ShouldContain(line => line.Contains("https://control.test/probe", StringComparison.Ordinal));
        string[] secrets = ["api.atlassian.com", Token, CanaryProject, CanaryTitle, CanaryBody];
        lines.Where(line => secrets.Any(secret => line.Contains(secret, StringComparison.Ordinal))).ShouldBeEmpty();
    }

    private sealed class MidBodyFailureStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("connection reset mid-body");

        public override int Read(Span<byte> buffer) => throw new IOException("connection reset mid-body");

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public string[] Lines => [.. _lines];

        public ILogger CreateLogger(string categoryName) => new Sink(_lines);

        public void Dispose()
        {
        }

        // Every level, the scopes and the exception text: a leak through any of them is a captured line.
        private sealed class Sink(ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                lines.Enqueue(state.ToString() ?? string.Empty);
                return null;
            }

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                lines.Enqueue($"{formatter(state, exception)} {exception}");
        }
    }
}
