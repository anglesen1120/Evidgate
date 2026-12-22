using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The answer's text never leaves the rows that hold it: a sentinel in the model's answer or in a thrown exception
/// message stays out of logs, Activity tags, metric tags, audit rows and the generation row's error and progress.
/// </summary>
public sealed partial class AuthoringChecklistGenerationTests
{
    private const string AnswerSentinel = "LEAK-ANS-4b2e";

    [Fact]
    public async Task Run_ModelAnswerSentinel_StaysOutOfLogsTelemetryAuditAndGenerationRow()
    {
        using var telemetry = new TelemetryCapture();
        await using var world = await SeedWorldAsync(
            spy => spy.Content = $$"""{"items":[{"title":"Checkout {{AnswerSentinel}}","description":"d","priority_evidence":"critical","requirement_refs":["r1"]}]}""");
        try
        {
            var started = await StartAsync(world);
            await RunAsync(world, started.Value!.GenerationId);

            // Npgsql traces statement text, so no query before the leak assertions may spell the sentinel.
            (await CountAsync(world, $"select count(*)::int from public.checklist_item where org_id = '{world.Org:D}' and title like 'Checkout %'")).ShouldBe(1);
            await AssertNoAnswerLeakAsync(world, telemetry);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_InvalidOutputWithSentinel_LeaksNowhere()
    {
        using var telemetry = new TelemetryCapture();
        await using var world = await SeedWorldAsync(
            spy => spy.Content = $$"""{"items":[{"title":"{{AnswerSentinel}}","priority_evidence":"urgent","requirement_refs":[]}]}""");
        try
        {
            var started = await StartAsync(world);
            await RunAsync(world, started.Value!.GenerationId);

            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and outcome_code = 'llm_schema_violation'")).ShouldBe(1);
            await AssertNoAnswerLeakAsync(world, telemetry);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_GatewayExceptionWithSentinel_LeaksNowhere()
    {
        using var telemetry = new TelemetryCapture();
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            world.Spy.Throw = new InvalidOperationException("provider failed: " + AnswerSentinel);

            await RunAsync(world, started.Value!.GenerationId);

            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and error ->> 'code' = 'llm_call_failed'")).ShouldBe(1);
            await AssertNoAnswerLeakAsync(world, telemetry);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    private async Task AssertNoAnswerLeakAsync(World world, TelemetryCapture telemetry)
    {
        telemetry.Values.ShouldNotBeEmpty();
        world.Logs.Messages.ShouldNotContain(message => message.Contains(AnswerSentinel, StringComparison.Ordinal));
        telemetry.Values.ShouldNotContain(value => value.Contains(AnswerSentinel, StringComparison.Ordinal));
        (await CountAsync(world, $"select count(*)::int from public.audit_log a where a.org_id = '{world.Org:D}' and a::text like '%{AnswerSentinel}%'")).ShouldBe(0);
        (await CountAsync(world, $"select count(*)::int from public.authoring_generation g where g.org_id = '{world.Org:D}' and g::text like '%{AnswerSentinel}%'")).ShouldBe(0);
    }

    /// <summary>Keeps every Activity tag/event and every metric tag/name observed while it is alive.</summary>
    private sealed class TelemetryCapture : IDisposable
    {
        private readonly ConcurrentQueue<string> _values = new();
        private readonly ActivityListener _activities;
        private readonly MeterListener _meters;

        internal TelemetryCapture()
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
