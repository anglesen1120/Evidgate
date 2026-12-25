using Evidgate.Modules.Authoring.Contracts;

namespace Evidgate.Modules.Usage.Application.GateMetrics;

/// <summary>
/// Pure gate arithmetic over counts read for each org. G1: ISO calendar weeks in UTC, each org is a team, an
/// active day is a day with a new authoring version, a generation or an import. G2: the percent of script
/// lineages first approved in the window that were stable. Every absence is <c>null</c> plus a closed reason,
/// never <c>0</c>.
/// </summary>
internal static class GateMetricCalculator
{
    /// <summary>Fewer first-approved lineages than this publish their counts but no G2 share.</summary>
    public const int G2SampleFloor = 10;

    private const string NotConfigured = "not_configured";

    /// <summary>Computes the G2 row: stable lineages over first-approved lineages, in percent.</summary>
    public static GateMetricSnapshotWriteRow ComputeG2(
        GateMetricWindow window,
        IReadOnlyList<AuthoringScriptStabilityFacts> orgs,
        Func<Guid>? newId = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(orgs);

        long approved = 0, stable = 0;
        foreach (var org in orgs)
        {
            approved += org.ApprovedLineages;
            stable += org.StableLineages;
        }

        var reason = approved == 0
            ? "no_shipped_scripts"
            : approved < G2SampleFloor ? "insufficient_sample" : null;

        return new GateMetricSnapshotWriteRow(
            (newId ?? Guid.CreateVersion7)(),
            "g2",
            GateMetricVocabulary.G2ThreeOfThreeShare,
            window.Start,
            window.End,
            approved == 0 ? null : stable,
            approved == 0 ? null : approved,
            reason is null ? 100m * stable / approved : null,
            reason,
            Samples(
                ("approved", approved),
                ("stable", stable),
                ("sample_floor", G2SampleFloor),
                ("weeks", window.Weeks)),
            GateMetricVocabulary.MetricVersion);
    }

    /// <summary>Computes the six G1 rows from one window's per-org counts.</summary>
    public static IReadOnlyList<GateMetricSnapshotWriteRow> ComputeG1(
        GateMetricWindow window,
        IReadOnlyList<GateMetricOrgCounts> orgs,
        Func<Guid>? newId = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(orgs);
        newId ??= Guid.CreateVersion7;

        var activeOrgs = 0;
        var threeWeekOrgs = 0;
        var returningOrgs = 0;
        DateOnly? firstActiveWeek = null;
        long covered = 0, live = 0, links = 0, exportRows = 0, exportedTeams = 0;
        long countedRuns = 0, blockedRuns = 0, cacheHits = 0, noCallRuns = 0;
        long costMicro = 0, unmetered = 0, blockedCalls = 0, unreconciled = 0;

        foreach (var org in orgs)
        {
            var days = org.ActiveDays.Where(window.Contains).Distinct().ToList();
            var weeks = days.Select(GateMetricWindow.WeekStart).Distinct().ToList();
            if (weeks.Count > 0)
            {
                activeOrgs++;
                if (weeks.Count >= 3)
                {
                    threeWeekOrgs++;
                }

                var first = weeks.Min();
                if (weeks.Any(week => week > first))
                {
                    returningOrgs++;
                }

                if (firstActiveWeek is null || first < firstActiveWeek)
                {
                    firstActiveWeek = first;
                }
            }

            covered += Math.Max(0, org.CoveredCases);
            live += Math.Max(0, org.LiveCases);
            links += Math.Max(0, org.ManualCaseLinks);
            exportRows += Math.Max(0, org.ExportRows);
            if (org.ExportRows > 0)
            {
                exportedTeams++;
            }

            countedRuns += Math.Max(0, org.CountedRuns);
            blockedRuns += Math.Max(0, org.BlockedRuns);
            cacheHits += Math.Max(0, org.CacheHitRuns);
            noCallRuns += Math.Max(0, org.NoCallRuns);
            costMicro += org.CostMicro;
            unmetered += Math.Max(0, org.UnmeteredCalls);
            blockedCalls += Math.Max(0, org.BlockedCalls);
            unreconciled += Math.Max(0, org.UnreconciledRuns);
        }

        var periodStart = firstActiveWeek ?? window.Start;
        var periodEnd = window.End;
        var rows = new List<GateMetricSnapshotWriteRow>(6);

        decimal? activeValue = activeOrgs == 0 ? null : activeOrgs;
        rows.Add(Row(
            newId, periodStart, periodEnd, "g1_active_teams",
            activeValue, null, activeValue,
            activeOrgs == 0 ? "insufficient_sample" : null,
            Samples(("teams", activeOrgs), ("weeks", window.Weeks))));

        decimal? threeValue = activeOrgs == 0 ? null : threeWeekOrgs;
        decimal? activeDenominator = activeOrgs == 0 ? null : activeOrgs;
        rows.Add(Row(
            newId, periodStart, periodEnd, "g1_teams_three_weeks",
            threeValue, activeDenominator, threeValue,
            activeOrgs == 0 ? "insufficient_sample" : null,
            Samples(("teams", threeWeekOrgs), ("cohort", activeOrgs), ("weeks", window.Weeks))));

        var weeklyValue = activeOrgs == 0 ? (decimal?)null : (decimal)returningOrgs / activeOrgs;
        decimal? returningNumerator = activeOrgs == 0 ? null : returningOrgs;
        rows.Add(Row(
            newId, periodStart, periodEnd, "g1_weekly_return",
            returningNumerator, activeDenominator, weeklyValue,
            activeOrgs == 0 ? "insufficient_sample" : null,
            Samples(("teams", returningOrgs), ("cohort", activeOrgs), ("weeks", window.Weeks))));

        var usageValue = live == 0 ? (decimal?)null : (decimal)covered / live;
        rows.Add(Row(
            newId, periodStart, periodEnd, "g1_usage_share",
            covered, live, usageValue,
            live == 0 ? "insufficient_sample" : null,
            Samples(("covered", covered), ("total", live), ("manual_case_links", links))));

        decimal? exportValue = exportRows == 0 ? null : exportRows;
        rows.Add(Row(
            newId, periodStart, periodEnd, "g1_exports",
            exportValue, null, exportValue,
            exportRows == 0 ? "export_not_recorded" : null,
            Samples(("teams_exported", exportedTeams))));

        var costReason = unmetered > 0 || unreconciled > 0
            ? "incomplete_cost"
            : countedRuns == 0 ? "insufficient_sample" : null;
        var costValue = costReason is null ? (decimal)costMicro / countedRuns : (decimal?)null;

        // A partial sum would read as a smaller cost, so an incomplete window publishes no numerator.
        decimal? costNumerator = costReason == "incomplete_cost" ? null : costMicro;
        rows.Add(Row(
            newId, periodStart, periodEnd, "g1_cost_per_ai_action",
            costNumerator, countedRuns, costValue, costReason,
            Samples(
                ("no_call_actions", noCallRuns + blockedRuns),
                ("cache_hit_actions", cacheHits),
                ("blocked_calls", blockedCalls),
                ("unmetered_calls", unmetered),
                ("unreconciled_calls", unreconciled))));

        return rows;
    }

    private static GateMetricSnapshotWriteRow Row(
        Func<Guid> newId,
        DateOnly periodStart,
        DateOnly periodEnd,
        string metric,
        decimal? numerator,
        decimal? denominator,
        decimal? value,
        string? unavailableReason,
        IReadOnlyDictionary<string, object?> sampleCounts) =>
        new(
            newId(),
            "g1",
            metric,
            periodStart,
            periodEnd,
            numerator,
            denominator,
            value,
            unavailableReason,
            sampleCounts,
            GateMetricVocabulary.MetricVersion);

    private static Dictionary<string, object?> Samples(params (string Key, object? Value)[] values)
    {
        var samples = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["external_filter"] = NotConfigured,
        };
        foreach (var (key, value) in values)
        {
            samples[key] = value;
        }

        return samples;
    }
}
