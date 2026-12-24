using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The parse alert rules are read from <c>infra/metrics/alerts.yaml</c> and evaluated over measurements recorded
/// on the real instruments: the parse-queue wait histogram the claimer publishes and the artifact-failure
/// counter the parse handler records. The p95 wait rule fires on two high five-minute windows, and the crash rule
/// counts only stage=parse, reason=parse_crashed.
/// </summary>
// Both instruments are process-wide: a parse test running beside this one would add measurements.
[Collection(ExclusiveTenancySuite.Name)]
public sealed class ParseAlertTests
{
    private const string WaitMetric = TaskQueueMetrics.ParseWaitHistogramName;
    private const string CrashMetric = EvidgateTelemetry.ArtifactFailureMetricName;
    private static readonly DateTimeOffset Hour0 = new(2026, 12, 23, 1, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AlertsFile_DefinesBothParseRulesAsData()
    {
        var rules = AlertsOnParseRunbook();

        var wait = rules.Single(rule => rule.Metric == WaitMetric);
        wait.Statistic.ShouldBe("p95");
        wait.WindowSeconds.ShouldBe(300);
        wait.ConsecutiveWindows.ShouldBe(2);
        wait.Selection.ShouldBeNull();

        var crash = rules.Single(rule => rule.Metric == CrashMetric);
        crash.Statistic.ShouldBe("sum");
        crash.WindowSeconds.ShouldBe(3600);
        var matchers = AlertRules.ParseSelection(crash.Selection);
        matchers.Count.ShouldBe(2);
        matchers["stage"].ShouldBe("parse");
        matchers["reason"].ShouldBe(ArtifactFailureCode.ParseCrashed);

        foreach (var rule in rules)
        {
            rule.Routing.ShouldBe("none", "no alert transport exists yet, so nothing pages anyone");
            rule.Severity.ShouldNotBeNullOrWhiteSpace();
            rule.Owner.ShouldNotBeNullOrWhiteSpace();
            File.Exists(Path.Combine(RepositoryPaths.RepoRoot, rule.Runbook))
                .ShouldBeTrue($"{rule.Id} names an existing runbook");
        }
    }

    [Fact]
    public void Alert_ParseQueueWaitP95_FiresAfterTwoHighWindows_NotOne_AndClearBreaks()
    {
        var rule = AlertsOnParseRunbook().Single(rule => rule.Metric == WaitMetric);
        using var capture = new ParseAlertMetricCapture();
        RuntimeHelpers.RunClassConstructor(typeof(TaskClaimer).TypeHandle);
        var wait = capture.WaitHistogram();
        var samples = new List<AlertSample>();
        capture.Take(Hour0);

        RecordWaitWindow(wait, high: true);
        samples.AddRange(capture.Take(Hour0));
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeFalse("one slow window is not enough");

        RecordWaitWindow(wait, high: true);
        samples.AddRange(capture.Take(Hour0.AddMinutes(5)));
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeTrue(
            "two consecutive windows with p95 wait above one minute fire the rule");

        RecordWaitWindow(wait, high: false);
        samples.AddRange(capture.Take(Hour0.AddMinutes(10)));
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeFalse("a fast window breaks the streak");
    }

    [Fact]
    public void Alert_ParseCrashRate_FiresOnParseCrashedOnly_AndIgnoresOtherReasons()
    {
        var rule = AlertsOnParseRunbook().Single(rule => rule.Metric == CrashMetric);
        using var capture = new ParseAlertMetricCapture();
        var samples = new List<AlertSample>();
        capture.Take(Hour0);

        for (var i = 0; i < 11; i++)
        {
            EvidgateTelemetry.RecordArtifactFailure("parse", ArtifactFailureCode.ParseCrashed);
        }

        samples.AddRange(capture.Take(Hour0));
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeFalse("one high hour is not enough");

        var hour1 = Hour0.AddHours(1);
        for (var i = 0; i < 11; i++)
        {
            EvidgateTelemetry.RecordArtifactFailure("parse", ArtifactFailureCode.ParseCrashed);
        }

        samples.AddRange(capture.Take(hour1));
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeTrue(
            "two consecutive hours above the crash threshold fire the rule");

        var hour2 = Hour0.AddHours(2);
        for (var i = 0; i < 20; i++)
        {
            EvidgateTelemetry.RecordArtifactFailure("parse", ArtifactFailureCode.ParseOom);
        }

        samples.AddRange(capture.Take(hour2));
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeFalse(
            "parse_oom failures are not parse_crash failures and break the streak");
    }

    private static List<AlertRule> AlertsOnParseRunbook() =>
        AlertRules.Load().Where(rule => rule.Runbook == "docs/runbooks/parse-queue.md").ToList();

    // Twenty values: the nearest-rank p95 is the 19th, so two slow values make it high and one does not.
    private static void RecordWaitWindow(Histogram<double> wait, bool high)
    {
        var highCount = high ? 2 : 1;
        for (var i = 0; i < highCount; i++)
        {
            wait.Record(600);
        }

        for (var i = highCount; i < 20; i++)
        {
            wait.Record(1);
        }
    }
}

/// <summary>Captures the two parse alert instruments while alive; callers record only through the real instruments.</summary>
internal sealed class ParseAlertMetricCapture : IDisposable
{
    private static readonly HashSet<string> Names =
    [
        TaskQueueMetrics.ParseWaitHistogramName,
        EvidgateTelemetry.ArtifactFailureMetricName,
    ];

    private readonly ConcurrentQueue<AlertSample> _pending = new();
    private readonly Dictionary<string, Instrument> _published = new(StringComparer.Ordinal);
    private readonly MeterListener _listener;

    internal ParseAlertMetricCapture()
    {
        _listener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name != EvidgateTelemetry.MeterName || !Names.Contains(instrument.Name))
                {
                    return;
                }

                _published[instrument.Name] = instrument;
                listener.EnableMeasurementEvents(instrument);
            },
        };
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
            _pending.Enqueue(new AlertSample(instrument.Name, value, default, Labels(tags))));
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            _pending.Enqueue(new AlertSample(instrument.Name, value, default, Labels(tags))));
        _listener.Start();
    }

    internal Histogram<double> WaitHistogram()
    {
        // The instrument may have been created before this listener started, so look up after the class init.
        return _published.TryGetValue(TaskQueueMetrics.ParseWaitHistogramName, out var found) && found is Histogram<double> wait
            ? wait
            : throw new InvalidOperationException("the parse-queue wait histogram was not published on the Evidgate meter");
    }

    internal IReadOnlyList<AlertSample> Take(DateTimeOffset at)
    {
        var taken = new List<AlertSample>();
        while (_pending.TryDequeue(out var row))
        {
            taken.Add(row with { At = at });
        }

        return taken;
    }

    public void Dispose() => _listener.Dispose();

    private static Dictionary<string, string>? Labels(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        if (tags.Length == 0)
        {
            return null;
        }

        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var tag in tags)
        {
            labels[tag.Key] = tag.Value?.ToString() ?? string.Empty;
        }

        return labels;
    }
}
