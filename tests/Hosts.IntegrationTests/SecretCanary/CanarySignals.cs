using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// Everything the process emitted on its trace and metric signals, kept as separate text lists: span names,
/// tag values, event tags and baggage on one side, metric tag values on the other. Listens to every source and
/// meter, not only the Evidgate ones, so a library that copies a header into a tag is covered.
/// </summary>
internal sealed class CanarySignals : IDisposable
{
    private readonly ConcurrentQueue<string> _spanTexts = new();
    private readonly ConcurrentQueue<string> _metricTexts = new();
    private readonly ActivityListener _activities;
    private readonly MeterListener _meters;

    internal CanarySignals()
    {
        _activities = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = CaptureSpan,
            ActivityStopped = CaptureSpan,
        };
        ActivitySource.AddActivityListener(_activities);

        _meters = new MeterListener
        {
            InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument),
        };
        _meters.SetMeasurementEventCallback<long>(CaptureMetric);
        _meters.SetMeasurementEventCallback<double>(CaptureMetric);
        _meters.SetMeasurementEventCallback<int>(CaptureMetric);
        _meters.SetMeasurementEventCallback<float>(CaptureMetric);
        _meters.SetMeasurementEventCallback<short>(CaptureMetric);
        _meters.SetMeasurementEventCallback<byte>(CaptureMetric);
        _meters.SetMeasurementEventCallback<decimal>(CaptureMetric);
        _meters.Start();
    }

    internal IReadOnlyList<string> SpanTexts => [.. _spanTexts];

    internal IReadOnlyList<string> MetricTexts => [.. _metricTexts];

    public void Dispose()
    {
        _activities.Dispose();
        _meters.Dispose();
    }

    private void CaptureSpan(Activity activity)
    {
        _spanTexts.Enqueue(activity.DisplayName);
        _spanTexts.Enqueue(activity.OperationName);
        if (activity.StatusDescription is { Length: > 0 } description)
        {
            _spanTexts.Enqueue(description);
        }

        foreach (var tag in activity.TagObjects)
        {
            _spanTexts.Enqueue(tag.Key + "=" + Format(tag.Value));
        }

        foreach (var item in activity.Events)
        {
            _spanTexts.Enqueue(item.Name);
            foreach (var tag in item.Tags)
            {
                _spanTexts.Enqueue(tag.Key + "=" + Format(tag.Value));
            }
        }

        foreach (var baggage in activity.Baggage)
        {
            _spanTexts.Enqueue(baggage.Key + "=" + baggage.Value);
        }
    }

    private void CaptureMetric<T>(
        Instrument instrument, T measurement, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
    {
        _metricTexts.Enqueue(instrument.Name);
        foreach (var tag in tags)
        {
            _metricTexts.Enqueue(tag.Key + "=" + Format(tag.Value));
        }
    }

    private static string Format(object? value) => value switch
    {
        null => string.Empty,
        string text => text,
        System.Collections.IEnumerable items => string.Join(",", items.Cast<object?>().Select(Format)),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };
}
