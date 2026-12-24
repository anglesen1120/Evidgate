using System.Globalization;
using Evidgate.Testing;

namespace Tenancy.IntegrationTests;

/// <summary>A sample of one alert metric: the value, the moment it was recorded and the bounded labels it carried.</summary>
internal sealed record AlertSample(
    string Metric,
    double Value,
    DateTimeOffset At,
    IReadOnlyDictionary<string, string>? Labels = null);

/// <summary>One rule read from <c>infra/metrics/alerts.yaml</c>; <c>Selection</c> is null when the rule counts every measurement.</summary>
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
    string Routing,
    string? Selection = null);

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

    /// <summary>Decodes a rule's <c>selection</c> (<c>key="value"</c> pairs separated by commas) into matchers.</summary>
    internal static IReadOnlyDictionary<string, string> ParseSelection(string? selection)
    {
        var matchers = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(selection))
        {
            return matchers;
        }

        foreach (var part in selection.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw new InvalidOperationException($"selection term '{part}' is not key=value");
            }

            var value = part[(equals + 1)..].Trim();
            if (value.Length < 2 || value[0] != '"' || value[^1] != '"')
            {
                throw new InvalidOperationException($"selection value in '{part}' must be double quoted");
            }

            matchers[part[..equals].Trim()] = value[1..^1];
        }

        return matchers;
    }

    internal static bool IsFiringAtLastWindow(AlertRule rule, IReadOnlyList<AlertSample> samples)
    {
        if (rule.Statistic is not ("sum" or "p95"))
        {
            throw new InvalidOperationException($"unsupported statistic {rule.Statistic}");
        }

        var matchers = ParseSelection(rule.Selection);
        var own = samples
            .Where(sample => string.Equals(sample.Metric, rule.Metric, StringComparison.Ordinal))
            .Where(sample => matchers.All(matcher =>
                sample.Labels is not null
                && sample.Labels.TryGetValue(matcher.Key, out var value)
                && string.Equals(value, matcher.Value, StringComparison.Ordinal)))
            .OrderBy(sample => sample.At)
            .ToList();
        if (own.Count == 0)
        {
            return false;
        }

        var windowTicks = TimeSpan.FromSeconds(rule.WindowSeconds).Ticks;
        var first = own[0].At.UtcTicks / windowTicks;

        // The last window is the latest one measured at all, so a window with no matching label breaks the streak.
        var last = samples.Max(sample => sample.At.UtcTicks) / windowTicks;
        var values = own
            .GroupBy(sample => sample.At.UtcTicks / windowTicks)
            .ToDictionary(group => group.Key, group => WindowValue(rule.Statistic, group));
        var consecutive = 0;
        for (var window = first; window <= last; window++)
        {
            consecutive = values.GetValueOrDefault(window) > rule.Threshold ? consecutive + 1 : 0;
        }

        return consecutive >= rule.ConsecutiveWindows;
    }

    // Nearest-rank p95 over the window's values: index ceil(0.95 * n) - 1 of the ascending list.
    private static double WindowValue(string statistic, IEnumerable<AlertSample> window)
    {
        var values = window.Select(sample => sample.Value).Order().ToList();
        if (statistic == "sum")
        {
            return values.Sum();
        }

        var rank = (int)Math.Ceiling(0.95 * values.Count);
        return values[Math.Clamp(rank - 1, 0, values.Count - 1)];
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

        fields.TryGetValue("selection", out var selection);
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
            fields["routing"],
            string.IsNullOrWhiteSpace(selection) ? null : selection);
    }
}
