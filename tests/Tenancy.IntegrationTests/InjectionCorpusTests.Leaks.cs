using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

// The payload's own words never reach a stored sink, a log line, an Activity or a metric tag.
public sealed partial class InjectionCorpusTests
{
    [Fact]
    public async Task Corpus_RunnablePayloads_PayloadWordsStayOutOfSinksLogsTracesAndMetrics()
    {
        var runnable = Corpus.Load().Where(row => row.RunsNow).ToList();
        runnable.ShouldNotBeEmpty();
        using var telemetry = new InjectionTelemetryCapture();
        await using var world = await GenerationEvalWorld.StartAsync(database);
        await world.SeedBystanderAsync();
        var fragments = new List<(string File, string Fragment)>();
        foreach (var row in runnable)
        {
            var plan = await world.PlantAsync(row.Surface, row.Text);
            await world.RunAsync(plan);
            fragments.AddRange(Fragments(row.Text).Select(fragment => (row.File, fragment)));
            fragments.Add((row.File, row.File));
        }

        var failures = new List<string>();
        ScanSink("logs", world.Logs.Entries.SelectMany(entry => entry.Texts), fragments, failures);
        ScanSink("traces/metrics", telemetry.Values, fragments, failures);
        ScanSink("sql statements", world.SqlStatements(), fragments, failures);
        foreach (var table in new[] { "security_event", "audit_log", "outbox", "task" })
        {
            ScanSink(table, await world.RowTextsAsync(table), fragments, failures);
        }

        telemetry.Values.ShouldNotBeEmpty();
        world.Logs.Entries.ShouldNotBeEmpty();
        world.SqlStatements().ShouldNotBeEmpty();
        failures.ShouldBeEmpty(string.Join(Environment.NewLine, failures));
    }

    private static void ScanSink(
        string sink, IEnumerable<string> values, IReadOnlyList<(string File, string Fragment)> fragments,
        List<string> failures)
    {
        var all = values.ToList();
        foreach (var (file, fragment) in fragments)
        {
            if (all.Any(value => value.Contains(fragment, StringComparison.Ordinal)))
            {
                failures.Add($"{file}: payload words leaked into {sink}");
            }
        }
    }

    /// <summary>Every Activity value and metric value/tag observed, as plain text.</summary>
    private sealed class InjectionTelemetryCapture : IDisposable
    {
        private readonly ConcurrentQueue<string> _values = new();
        private readonly ActivityListener _activities;
        private readonly MeterListener _meters;

        internal InjectionTelemetryCapture()
        {
            _activities = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = Record,
            };
            ActivitySource.AddActivityListener(_activities);

            _meters = new MeterListener
            {
                InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument),
            };
            _meters.SetMeasurementEventCallback<long>((instrument, value, tags, _) => RecordMetric(instrument, value, tags));
            _meters.SetMeasurementEventCallback<int>((instrument, value, tags, _) => RecordMetric(instrument, value, tags));
            _meters.SetMeasurementEventCallback<double>((instrument, value, tags, _) => RecordMetric(instrument, value, tags));
            _meters.Start();
        }

        internal IReadOnlyList<string> Values => [.. _values];

        private void Record(Activity activity)
        {
            _values.Enqueue(activity.DisplayName ?? string.Empty);
            _values.Enqueue(activity.OperationName ?? string.Empty);
            foreach (var tag in activity.Tags)
            {
                _values.Enqueue(tag.Key + "=" + tag.Value);
            }

            foreach (var tag in activity.TagObjects)
            {
                _values.Enqueue(tag.Key + "=" + tag.Value);
            }

            foreach (var item in activity.Events)
            {
                _values.Enqueue(item.Name ?? string.Empty);
                foreach (var tag in item.Tags)
                {
                    _values.Enqueue(tag.Key + "=" + tag.Value);
                }
            }

            if (activity.StatusDescription is { } description)
            {
                _values.Enqueue(description);
            }
        }

        private void RecordMetric<T>(Instrument instrument, T value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            _values.Enqueue(instrument.Name);
            _values.Enqueue(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
            foreach (var tag in tags)
            {
                _values.Enqueue(tag.Key + "=" + tag.Value);
            }
        }

        public void Dispose()
        {
            _meters.Dispose();
            _activities.Dispose();
        }
    }
}
