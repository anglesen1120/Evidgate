using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The token and its secret half appear in no stored row, audit entry, log, trace, metric or error body.</summary>
public sealed partial class ReportShareTests
{
    [Fact]
    public async Task Share_SecretIsAbsentFromTableRow_AuditAndErrorBodies()
    {
        await using var world = await StartWorldAsync(fixture);
        var seed = await SeedReportAsync(world);
        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var token = issued.Text("token")!;
        var secret = SecretOf(token);

        var row = await Scalar<string>(
            world,
            $"select row_to_json(s)::text from public.test_report_share s where org_id = '{world.Org:D}'");
        var audit = await Scalar<string>(
            world,
            $"""
            select json_agg(json_build_object('action', action, 'object', object_id, 'metadata', metadata))::text
              from public.audit_log where org_id = '{world.Org:D}' and action like 'authoring.report.share.%'
            """);
        row.ShouldNotContain(token);
        row.ShouldNotContain(secret);
        audit.ShouldNotContain(token);
        audit.ShouldNotContain(secret);

        var wrong = token[..^1] + (token[^1] == 'A' ? 'B' : 'A');
        var refused = await ReadSharedAsync(world.Client, wrong);
        refused.Status.ShouldBe(HttpStatusCode.NotFound);
        refused.Body.GetRawText().ShouldNotContain(token);
        refused.Body.GetRawText().ShouldNotContain(secret);
    }

    [Fact]
    public async Task Share_SecretIsAbsentFromLogsTracesAndMetrics()
    {
        using var logs = new CapturedTelemetry();
        var configuration = new Dictionary<string, string?>(TenancyApiFactory.Keys.Configuration, StringComparer.Ordinal)
        {
            ["Logging:LogLevel:Default"] = "Trace",
        };
        await using var world = await StartWorldAsync(
            fixture, configuration, services => services.AddLogging(logging => logging.AddProvider(logs)));
        var seed = await SeedReportAsync(world);
        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var token = issued.Text("token")!;
        var secret = SecretOf(token);

        (await ReadSharedAsync(world.Client, token)).Status.ShouldBe(HttpStatusCode.OK);
        var wrong = token[..^1] + (token[^1] == 'A' ? 'B' : 'A');
        (await ReadSharedAsync(world.Client, wrong)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await ReadSharedAsync(world.Client, token + "x")).Status.ShouldBe(HttpStatusCode.NotFound);

        var captured = logs.Lines;
        var wrongSecret = SecretOf(wrong);
        // Positive controls: the capture saw this host's log lines and the read's own trace and duration metric.
        captured.ShouldContain(line => line.StartsWith("log ", StringComparison.Ordinal));
        foreach (var kind in new[] { "span ", "metric " })
        {
            captured.ShouldContain(line => line.StartsWith(kind, StringComparison.Ordinal)
                && line.Contains("ReadSharedTestReportQuery", StringComparison.Ordinal));
        }

        captured.ShouldNotContain(line => line.Contains(secret, StringComparison.Ordinal));
        captured.ShouldNotContain(line => line.Contains(wrongSecret, StringComparison.Ordinal));
    }

    // Every log line (all levels, scopes and exceptions), every finished span and every metric tag of the process.
    private sealed class CapturedTelemetry : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();
        private readonly ActivityListener _traces;
        private readonly MeterListener _metrics = new();

        internal CapturedTelemetry()
        {
            _traces = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => _lines.Enqueue(
                    $"span {activity.OperationName} {activity.DisplayName} {activity.StatusDescription} "
                    + string.Join(' ', activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}"))
                    + string.Join(' ', activity.Baggage.Select(item => $"{item.Key}={item.Value}"))
                    + string.Join(' ', activity.Events.SelectMany(e => e.Tags).Select(tag => $"{tag.Key}={tag.Value}"))),
            };
            ActivitySource.AddActivityListener(_traces);
            _metrics.InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument);
            _metrics.SetMeasurementEventCallback<long>((instrument, _, tags, _) => Measured(instrument, tags));
            _metrics.SetMeasurementEventCallback<int>((instrument, _, tags, _) => Measured(instrument, tags));
            _metrics.SetMeasurementEventCallback<double>((instrument, _, tags, _) => Measured(instrument, tags));
            _metrics.Start();
        }

        internal string[] Lines => [.. _lines];

        public ILogger CreateLogger(string categoryName) => new Sink(_lines);

        public void Dispose()
        {
            _traces.Dispose();
            _metrics.Dispose();
        }

        private void Measured(Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
            _lines.Enqueue($"metric {instrument.Name} " + string.Join(' ', tags.ToArray().Select(t => $"{t.Key}={t.Value}")));

        private sealed class Sink(ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                lines.Enqueue($"log scope {state}");
                return null;
            }

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                lines.Enqueue($"log {formatter(state, exception)} {state} {exception}");
        }
    }
}
