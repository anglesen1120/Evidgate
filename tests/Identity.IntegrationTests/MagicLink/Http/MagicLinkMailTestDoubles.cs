using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.Modules.Notifications.Contracts;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Http;

internal sealed class ThrowingSignInLinkMailer : ISignInLinkMailer
{
    private readonly TaskCompletionSource<string> _link = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken) => ValueTask.FromResult(true);

    public async Task<string> WaitForLinkAsync() =>
        await _link.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    public Task<SignInLinkMailOutcome> SendAsync(
        string recipient,
        string locale,
        Uri link,
        CancellationToken cancellationToken)
    {
        _link.TrySetResult(link.AbsoluteUri);
        throw new InvalidOperationException($"provider failed for {recipient} {link} CANARY-DELIVERY");
    }
}

internal sealed class MailMetricProbe : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly ConcurrentQueue<string> _tags = new();
    private readonly ConcurrentQueue<string> _results = new();

    public MailMetricProbe()
    {
        _listener.InstrumentPublished = (instrument, meter) =>
        {
            if (instrument.Meter.Name == EvidgateTelemetry.MeterName
                && instrument.Name == EvidgateTelemetry.MagicLinkMailMetricName)
            {
                meter.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                _tags.Enqueue($"{tag.Key}={tag.Value}");
                if (tag.Key == "result")
                {
                    _results.Enqueue(tag.Value?.ToString() ?? string.Empty);
                }
            }
        });
        _listener.Start();
    }

    public IReadOnlyList<string> Tags => [.. _tags];

    public int Count(string result) => _results.Count(item => item == result);

    public async Task WaitForCountAsync(string result, int atLeast, TimeSpan timeout)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * timeout.TotalSeconds);
        while (Count(result) < atLeast)
        {
            if (Stopwatch.GetTimestamp() > deadline)
            {
                throw new TimeoutException($"metric result={result} never reached {atLeast}");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken);
        }
    }

    public void Dispose() => _listener.Dispose();
}
