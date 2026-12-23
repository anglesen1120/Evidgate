using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.Modules.Evidence.Application.Deletion;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The two alert rules are read from <c>infra/metrics/alerts.yaml</c> and evaluated by this test's own evaluator over
/// measurements captured from the real retention and sweeper handlers: a stuck backlog fires only after two
/// consecutive windows, a clear window breaks the streak, and a dry run records nothing.
/// </summary>
[Trait("Category", "Docker")]
[Collection(ExclusiveTenancySuite.Name)]
public sealed class EvidenceDeletionAlertTests(
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    private static readonly DateTimeOffset Cycle0 = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);

    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    private readonly TenancyHostPool _hosts = hosts;

    [Fact]
    public void AlertsFile_DefinesBothRulesAsData_WithNoRouting()
    {
        var rules = AlertRules.Load();

        rules.Count.ShouldBe(2);
        var retention = RuleFor(rules, EvidgateTelemetry.RetentionBacklogMetricName);
        retention.WindowSeconds.ShouldBe(86400, "the daily retention schedule's fire interval");
        var sweep = RuleFor(rules, EvidgateTelemetry.SweepOpenOrphansMetricName);
        sweep.WindowSeconds.ShouldBe(3600, "the hourly sweeper schedule's fire interval");

        foreach (var rule in rules)
        {
            rule.Statistic.ShouldBe("sum");
            rule.Threshold.ShouldBe(0);
            rule.ConsecutiveWindows.ShouldBe(2);
            rule.Severity.ShouldNotBeNullOrWhiteSpace();
            rule.Owner.ShouldNotBeNullOrWhiteSpace();
            rule.Routing.ShouldBe("none", "no alert transport exists yet, so nothing pages anyone");
            File.Exists(Path.Combine(RepositoryPaths.RepoRoot, rule.Runbook))
                .ShouldBeTrue($"{rule.Id} names an existing runbook");
        }
    }

    [Fact]
    public async Task Alert_RetentionBacklog_FiresAfterTwoCycles_NotOne()
    {
        var rule = RuleFor(AlertRules.Load(), EvidgateTelemetry.RetentionBacklogMetricName);
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        await world.SeedArtifactAsync(tenant, new ArtifactSeed { CreatedAt = Cycle0.AddDays(-15) }, Cycle0);
        var stuck = StuckRetentionStorage(world);
        using var capture = new EvidenceDeletionMetricCapture();
        var samples = new List<AlertSample>();

        await RunStuckRetentionAsync(world, tenant, Cycle0, stuck);
        samples.AddRange(capture.Take(Cycle0));
        samples.ShouldContain(sample => sample.Metric == rule.Metric && sample.Value == 1);
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeFalse("one stuck cycle is not enough");

        var day1 = Cycle0.AddDays(1);
        await RunStuckRetentionAsync(world, tenant, day1, stuck);
        samples.AddRange(capture.Take(day1));
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeTrue(
            "two consecutive stuck daily cycles fire the rule");

        var day2 = Cycle0.AddDays(2);
        await world.RunRetentionAsync(tenant, day2);
        samples.AddRange(capture.Take(day2));
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeFalse(
            "a clear run records a zero backlog and breaks the streak");
    }

    [Fact]
    public async Task Alert_RetentionBacklog_DryRunIsSilent()
    {
        var rule = RuleFor(AlertRules.Load(), EvidgateTelemetry.RetentionBacklogMetricName);
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var expired = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Cycle0.AddDays(-15) }, Cycle0);
        using var capture = new EvidenceDeletionMetricCapture();

        await world.RunRetentionAsync(
            tenant,
            Cycle0,
            new RetentionRun { Options = new RetentionJobOptions { Enabled = true, DryRun = true } });

        var taken = capture.Take(Cycle0);
        taken.ShouldBeEmpty("a dry run records no backlog");
        AlertRules.IsFiringAtLastWindow(rule, taken).ShouldBeFalse();
        (await world.StateAsync(tenant, expired.Id)).ShouldBe("ready");
    }

    [Fact]
    public async Task Alert_RetentionBacklog_SilentForStuckClearStuck()
    {
        var rule = RuleFor(AlertRules.Load(), EvidgateTelemetry.RetentionBacklogMetricName);
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        await world.SeedArtifactAsync(tenant, new ArtifactSeed { CreatedAt = Cycle0.AddDays(-15) }, Cycle0);
        var stuck = StuckRetentionStorage(world);
        using var capture = new EvidenceDeletionMetricCapture();
        var samples = new List<AlertSample>();

        await RunStuckRetentionAsync(world, tenant, Cycle0, stuck);
        samples.AddRange(capture.Take(Cycle0));
        var day1 = Cycle0.AddDays(1);
        await world.RunRetentionAsync(tenant, day1);
        samples.AddRange(capture.Take(day1));
        await world.SeedArtifactAsync(tenant, new ArtifactSeed { CreatedAt = day1.AddDays(-15) }, day1);
        var day2 = Cycle0.AddDays(2);
        await RunStuckRetentionAsync(world, tenant, day2, stuck);
        samples.AddRange(capture.Take(day2));

        samples.Select(sample => sample.Value).ShouldBe([1, 0, 1]);
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeFalse("the clear day broke the streak");
    }

    [Fact]
    public async Task Alert_SweepOrphans_FiresAfterTwoCycles_NotOne()
    {
        var rule = RuleFor(AlertRules.Load(), EvidgateTelemetry.SweepOpenOrphansMetricName);
        await using var world = await EvidenceSweeperWorld.StartAsync(_fixture, _store, _hosts);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var orphan = await world.SeedOrphanObjectAsync(world.Clock.GetUtcNow() - TimeSpan.FromHours(49));
        world.Spy.Fault = RefuseDeleteOf(orphan.ObjectKey);
        using var capture = new EvidenceDeletionMetricCapture();
        var samples = new List<AlertSample>();

        var hour0 = world.Clock.GetUtcNow();
        await world.RunAsync();
        samples.AddRange(capture.Take(hour0));
        samples.ShouldContain(sample => sample.Metric == rule.Metric && sample.Value == 1);
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeFalse("one stuck cycle is not enough");

        world.Advance(TimeSpan.FromHours(1));
        var hour1 = world.Clock.GetUtcNow();
        await world.RunAsync();
        samples.AddRange(capture.Take(hour1));
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeTrue(
            "two consecutive stuck hourly windows fire the rule");

        world.Spy.Fault = null;
        world.Advance(TimeSpan.FromHours(1));
        var hour2 = world.Clock.GetUtcNow();
        await world.RunAsync();
        samples.AddRange(capture.Take(hour2));
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeFalse(
            "a clear sweep records zero open orphans and breaks the streak");
        (await world.ObjectExistsAsync(orphan.ObjectKey)).ShouldBeFalse();
    }

    [Fact]
    public async Task Alert_SweepOrphans_DryRunIsSilent()
    {
        var rule = RuleFor(AlertRules.Load(), EvidgateTelemetry.SweepOpenOrphansMetricName);
        await using var world = await EvidenceSweeperWorld.StartAsync(_fixture, _store, _hosts);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var orphan = await world.SeedOrphanObjectAsync(world.Clock.GetUtcNow() - TimeSpan.FromHours(49));
        using var capture = new EvidenceDeletionMetricCapture();

        await world.RunAsync(dryRun: true);

        var taken = capture.Take(world.Clock.GetUtcNow());
        taken.ShouldBeEmpty("a dry run records no open orphans");
        AlertRules.IsFiringAtLastWindow(rule, taken).ShouldBeFalse();
        (await world.ObjectExistsAsync(orphan.ObjectKey)).ShouldBeTrue();
    }

    [Fact]
    public async Task Alert_SweepOrphans_SilentForStuckClearStuck()
    {
        var rule = RuleFor(AlertRules.Load(), EvidgateTelemetry.SweepOpenOrphansMetricName);
        await using var world = await EvidenceSweeperWorld.StartAsync(_fixture, _store, _hosts);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var first = await world.SeedOrphanObjectAsync(world.Clock.GetUtcNow() - TimeSpan.FromHours(49));
        world.Spy.Fault = RefuseDeleteOf(first.ObjectKey);
        using var capture = new EvidenceDeletionMetricCapture();
        var samples = new List<AlertSample>();

        var hour0 = world.Clock.GetUtcNow();
        await world.RunAsync();
        samples.AddRange(capture.Take(hour0));

        world.Spy.Fault = null;
        world.Advance(TimeSpan.FromHours(1));
        var hour1 = world.Clock.GetUtcNow();
        await world.RunAsync();
        samples.AddRange(capture.Take(hour1));

        world.Advance(TimeSpan.FromHours(1));
        var second = await world.SeedOrphanObjectAsync(world.Clock.GetUtcNow() - TimeSpan.FromHours(49));
        world.Spy.Fault = RefuseDeleteOf(second.ObjectKey);
        var hour2 = world.Clock.GetUtcNow();
        await world.RunAsync();
        samples.AddRange(capture.Take(hour2));

        samples.Select(sample => sample.Value).ShouldBe([1, 0, 1]);
        AlertRules.IsFiringAtLastWindow(rule, samples).ShouldBeFalse("the clear hour broke the streak");
    }

    private static Func<string, string, Exception?> RefuseDeleteOf(string objectKey) =>
        (op, key) => op == "delete" && key == objectKey
            ? EvidenceSweeperStorageSpy.Refusal("delete")
            : null;

    private static AlertRule RuleFor(IReadOnlyList<AlertRule> rules, string metric) =>
        rules.Single(rule => rule.Metric == metric);

    private static RetentionFaultStorage StuckRetentionStorage(EvidenceRetentionWorld world) =>
        new(world.Storage) { Fault = RetentionFault.RefuseDelete };

    private static Task<InvalidOperationException> RunStuckRetentionAsync(
        EvidenceRetentionWorld world,
        RetentionTenant tenant,
        DateTimeOffset now,
        RetentionFaultStorage storage) =>
        Should.ThrowAsync<InvalidOperationException>(() =>
            world.RunRetentionAsync(tenant, now, new RetentionRun { Storage = storage }));
}

internal sealed record AlertSample(string Metric, long Value, DateTimeOffset At);

internal sealed record AlertRule(
    string Id,
    string Metric,
    string Statistic,
    long WindowSeconds,
    long Threshold,
    int ConsecutiveWindows,
    string Severity,
    string Owner,
    string Runbook,
    string Routing);

/// <summary>
/// Minimal reader for the committed <c>alerts.yaml</c> rule list and the test-side threshold evaluator. Production
/// has no evaluator; this is the only code that reads the file and decides whether a rule would fire.
/// </summary>
internal static class AlertRules
{
    private static readonly string[] RequiredFields =
    [
        "id",
        "metric",
        "statistic",
        "window_seconds",
        "threshold",
        "consecutive_windows",
        "severity",
        "owner",
        "runbook",
        "routing",
    ];

    internal static IReadOnlyList<AlertRule> Load()
    {
        var path = Path.Combine(RepositoryPaths.RepoRoot, "infra", "metrics", "alerts.yaml");
        var parsed = new List<Dictionary<string, string>>();
        Dictionary<string, string>? current = null;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0 || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var startsItem = line.StartsWith("  - ", StringComparison.Ordinal);
            var isField = !startsItem && line.StartsWith("    ", StringComparison.Ordinal)
                && (line.Length == 4 || line[4] != ' ');
            if (!startsItem && !isField)
            {
                continue;
            }

            if (startsItem)
            {
                current = new Dictionary<string, string>(StringComparer.Ordinal);
                parsed.Add(current);
            }

            if (current is null)
            {
                throw new InvalidOperationException("alerts.yaml has a rule field outside a rule");
            }

            var pair = line[4..];
            var colon = pair.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                current[pair[..colon].Trim()] = pair[(colon + 1)..].Trim();
            }
        }

        return parsed.Select(ToRule).ToList();
    }

    internal static bool IsFiringAtLastWindow(AlertRule rule, IReadOnlyList<AlertSample> samples)
    {
        if (!string.Equals(rule.Statistic, "sum", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"unsupported statistic {rule.Statistic}");
        }

        var own = samples
            .Where(sample => string.Equals(sample.Metric, rule.Metric, StringComparison.Ordinal))
            .OrderBy(sample => sample.At)
            .ToList();
        if (own.Count == 0)
        {
            return false;
        }

        var windowTicks = TimeSpan.FromSeconds(rule.WindowSeconds).Ticks;
        var first = own[0].At.UtcTicks / windowTicks;
        var last = own[^1].At.UtcTicks / windowTicks;
        var sums = own
            .GroupBy(sample => sample.At.UtcTicks / windowTicks)
            .ToDictionary(group => group.Key, group => group.Sum(sample => sample.Value));
        var consecutive = 0;
        for (var window = first; window <= last; window++)
        {
            consecutive = sums.GetValueOrDefault(window) > rule.Threshold ? consecutive + 1 : 0;
        }

        return consecutive >= rule.ConsecutiveWindows;
    }

    private static AlertRule ToRule(Dictionary<string, string> fields)
    {
        foreach (var field in RequiredFields)
        {
            if (!fields.TryGetValue(field, out var value) || string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidOperationException($"alerts.yaml rule is missing {field}");
            }
        }

        return new AlertRule(
            fields["id"],
            fields["metric"],
            fields["statistic"],
            long.Parse(fields["window_seconds"], CultureInfo.InvariantCulture),
            long.Parse(fields["threshold"], CultureInfo.InvariantCulture),
            int.Parse(fields["consecutive_windows"], CultureInfo.InvariantCulture),
            fields["severity"],
            fields["owner"],
            fields["runbook"],
            fields["routing"]);
    }
}

/// <summary>Captures the two histogram instruments while alive; callers join the exclusive suite so no other test records.</summary>
internal sealed class EvidenceDeletionMetricCapture : IDisposable
{
    private static readonly HashSet<string> Names =
    [
        EvidgateTelemetry.RetentionBacklogMetricName,
        EvidgateTelemetry.SweepOpenOrphansMetricName,
    ];

    private readonly ConcurrentQueue<(string Metric, long Value)> _pending = new();
    private readonly MeterListener _listener;

    internal EvidenceDeletionMetricCapture()
    {
        _listener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == EvidgateTelemetry.MeterName && Names.Contains(instrument.Name))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
            _pending.Enqueue((instrument.Name, value)));
        _listener.Start();
    }

    internal IReadOnlyList<AlertSample> Take(DateTimeOffset at)
    {
        var taken = new List<AlertSample>();
        while (_pending.TryDequeue(out var row))
        {
            taken.Add(new AlertSample(row.Metric, row.Value, at));
        }

        return taken;
    }

    public void Dispose() => _listener.Dispose();
}
