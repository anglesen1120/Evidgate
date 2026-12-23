using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Persistence.PlatformSettings;

/// <summary>Publish and apply counts and the delay between a publish and its use. No value is ever a label.</summary>
public static class PlatformSettingsMetrics
{
    /// <summary>The application meter; this block does not reference Observability, so the name is repeated here.</summary>
    internal const string MeterName = "Evidgate";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> Operations = Meter.CreateCounter<long>(
        "platform_setting_operations_total",
        unit: "{operation}",
        description: "Platform setting publishes, applies and refreshes by outcome.");

    private static readonly Histogram<double> ApplyLag = Meter.CreateHistogram<double>(
        "platform_setting_apply_lag_seconds",
        unit: "s",
        description: "Time from a setting revision's commit to a process applying it.");

    /// <summary>Counts a publish that ended with a new revision.</summary>
    public static void RecordPublished() => Count("publish", "ok");

    /// <summary>Counts a publish refused because the revision it was based on is no longer current.</summary>
    public static void RecordPublishStale() => Count("publish", "stale");

    /// <summary>Counts a publish refused for any other reason.</summary>
    public static void RecordPublishRefused() => Count("publish", "refused");

    /// <summary>Counts a revision a process applied after an earlier one, with how long it took.</summary>
    public static void RecordApplied(TimeSpan lag)
    {
        Count("apply", "ok");
        ApplyLag.Record(Math.Max(lag.TotalSeconds, 0));
    }

    /// <summary>Counts a pointer or secret read that could not be used.</summary>
    public static void RecordRefreshFailed() => Count("refresh", "failed");

    private static void Count(string operation, string outcome) =>
        Operations.Add(
            1,
            new KeyValuePair<string, object?>("operation", operation),
            new KeyValuePair<string, object?>("outcome", outcome));
}
