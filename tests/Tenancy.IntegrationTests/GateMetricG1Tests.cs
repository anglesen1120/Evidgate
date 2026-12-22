using System.Globalization;
using Evidgate.Modules.Usage.Application.GateMetrics;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Unit tests of the pure G1 gate metric arithmetic.</summary>
public sealed class GateMetricG1Tests
{
    private static readonly GateMetricWindow Window = new(new DateOnly(2024, 12, 9), new DateOnly(2025, 1, 13));

    private static GateMetricSnapshotWriteRow Row(IReadOnlyList<GateMetricSnapshotWriteRow> rows, string metric) =>
        rows.Single(row => row.Metric == metric);

    private static GateMetricOrgCounts Counts(
        IReadOnlyList<DateOnly>? days = null,
        long countedRuns = 0,
        long cacheHitRuns = 0,
        long noCallRuns = 0,
        long covered = 0,
        long live = 0,
        long links = 0,
        long costMicro = 0,
        long unmetered = 0,
        long blockedCalls = 0,
        long blockedRuns = 0,
        long unreconciled = 0,
        long exportRows = 0) =>
        new(
            days ?? [],
            countedRuns,
            cacheHitRuns,
            noCallRuns,
            covered,
            live,
            links,
            costMicro,
            unmetered,
            blockedCalls,
            blockedRuns,
            unreconciled,
            exportRows);

    private static long Long(GateMetricSnapshotWriteRow row, string key) =>
        Convert.ToInt64(row.SampleCounts[key], CultureInfo.InvariantCulture);

    [Fact]
    public void ActiveTeamsThreeWeekTeamsWeeklyReturnAndCohortAreHandComputed()
    {
        var orgA = Counts(days:
        [
            new DateOnly(2024, 12, 9),
            new DateOnly(2024, 12, 10),
            new DateOnly(2024, 12, 30),
            new DateOnly(2025, 1, 6),
        ]);
        var orgB = Counts(days:
        [
            new DateOnly(2024, 12, 29),
            new DateOnly(2024, 12, 30),
        ]);

        var rows = GateMetricCalculator.ComputeG1(Window, [orgA, orgB]);

        rows.Count.ShouldBe(6);
        rows.Select(row => row.Metric).ShouldBe(GateMetricVocabulary.G1Metrics);
        rows.ShouldAllBe(row => row.Gate == "g1" && row.MetricVersion == 1);
        rows.ShouldAllBe(row => row.Id != Guid.Empty);
        rows.ShouldAllBe(row => Equals(row.SampleCounts["external_filter"], "not_configured"));

        var active = Row(rows, "g1_active_teams");
        active.Numerator.ShouldBe(2m);
        active.Value.ShouldBe(2m);
        active.Denominator.ShouldBeNull();
        active.UnavailableReason.ShouldBeNull();
        Long(active, "teams").ShouldBe(2);

        var three = Row(rows, "g1_teams_three_weeks");
        three.Numerator.ShouldBe(1m);
        three.Denominator.ShouldBe(2m);
        three.Value.ShouldBe(1m);
        Long(three, "cohort").ShouldBe(2);

        var weekly = Row(rows, "g1_weekly_return");
        weekly.Numerator.ShouldBe(2m);
        weekly.Denominator.ShouldBe(2m);
        weekly.Value.ShouldBe(1m);
        Long(weekly, "teams").ShouldBe(2);
        Long(weekly, "cohort").ShouldBe(2);

        active.PeriodStart.ShouldBe(new DateOnly(2024, 12, 9));
        active.PeriodEnd.ShouldBe(new DateOnly(2025, 1, 13));
    }

    [Fact]
    public void ThreeWeeksIsDistinctIsoWeeks()
    {
        var sameWeek = Counts(days:
        [
            new DateOnly(2024, 12, 30),
            new DateOnly(2024, 12, 31),
            new DateOnly(2025, 1, 1),
        ]);
        var threeWeeks = Counts(days:
        [
            new DateOnly(2024, 12, 23),
            new DateOnly(2024, 12, 30),
            new DateOnly(2025, 1, 6),
        ]);

        var rows = GateMetricCalculator.ComputeG1(Window, [sameWeek, threeWeeks]);

        var three = Row(rows, "g1_teams_three_weeks");
        three.Numerator.ShouldBe(1m);
        three.Denominator.ShouldBe(2m);
        three.Value.ShouldBe(1m);
        Row(rows, "g1_active_teams").Value.ShouldBe(2m);
    }

    [Fact]
    public void WeeklyReturnCohortCountsOnlyReturningTeams()
    {
        var returning = Counts(days: [new DateOnly(2024, 12, 9), new DateOnly(2024, 12, 16)]);
        var singleWeek = Counts(days: [new DateOnly(2024, 12, 23)]);

        var rows = GateMetricCalculator.ComputeG1(Window, [returning, singleWeek]);

        var weekly = Row(rows, "g1_weekly_return");
        weekly.Numerator.ShouldBe(1m);
        weekly.Denominator.ShouldBe(2m);
        weekly.Value.ShouldBe(0.5m);
        Long(weekly, "cohort").ShouldBe(2);
        Long(weekly, "teams").ShouldBe(1);
    }

    [Fact]
    public void DivergentActivityNotCounted()
    {
        var outside = Counts(days:
        [
            new DateOnly(2024, 12, 8),
            new DateOnly(2025, 1, 13),
        ]);

        var rows = GateMetricCalculator.ComputeG1(Window, [outside]);

        var active = Row(rows, "g1_active_teams");
        active.Value.ShouldBeNull();
        active.Numerator.ShouldBeNull();
        active.UnavailableReason.ShouldBe("insufficient_sample");
        Row(rows, "g1_teams_three_weeks").UnavailableReason.ShouldBe("insufficient_sample");
        Row(rows, "g1_weekly_return").UnavailableReason.ShouldBe("insufficient_sample");
        active.PeriodStart.ShouldBe(Window.Start);
    }

    [Fact]
    public void CoverageSummedPerOrg()
    {
        var first = Counts(covered: 3, live: 4, links: 1);
        var second = Counts(covered: 1, live: 6, links: 2);

        var rows = GateMetricCalculator.ComputeG1(Window, [first, second]);

        var share = Row(rows, "g1_usage_share");
        share.Numerator.ShouldBe(4m);
        share.Denominator.ShouldBe(10m);
        share.Value.ShouldBe(0.4m);
        Long(share, "covered").ShouldBe(4);
        Long(share, "total").ShouldBe(10);
        Long(share, "manual_case_links").ShouldBe(3);
    }

    [Fact]
    public void ZeroLiveCasesIsInsufficientSample()
    {
        var rows = GateMetricCalculator.ComputeG1(Window, [Counts(covered: 0, live: 0, links: 2)]);

        var share = Row(rows, "g1_usage_share");
        share.Value.ShouldBeNull();
        share.UnavailableReason.ShouldBe("insufficient_sample");
        Long(share, "manual_case_links").ShouldBe(2);
    }

    [Fact]
    public void ExportIsNullExportNotRecorded()
    {
        var none = GateMetricCalculator.ComputeG1(Window, [Counts()]);
        var missing = Row(none, "g1_exports");
        missing.Value.ShouldBeNull();
        missing.Numerator.ShouldBeNull();
        missing.UnavailableReason.ShouldBe("export_not_recorded");
        Long(missing, "teams_exported").ShouldBe(0);

        var present = GateMetricCalculator.ComputeG1(Window, [Counts(exportRows: 2), Counts(exportRows: 1), Counts()]);
        var found = Row(present, "g1_exports");
        found.Value.ShouldBe(3m);
        found.Numerator.ShouldBe(3m);
        found.UnavailableReason.ShouldBeNull();
        Long(found, "teams_exported").ShouldBe(2);
    }

    [Fact]
    public void CostIsProviderMeasuredNotCredited()
    {
        var rows = GateMetricCalculator.ComputeG1(Window, [Counts(countedRuns: 2, costMicro: 1500)]);

        var cost = Row(rows, "g1_cost_per_ai_action");
        cost.Numerator.ShouldBe(1500m);
        cost.Denominator.ShouldBe(2m);
        cost.Value.ShouldBe(750m);
        cost.UnavailableReason.ShouldBeNull();
    }

    [Fact]
    public void CacheHitIsNoCallAction()
    {
        var rows = GateMetricCalculator.ComputeG1(
            Window,
            [Counts(countedRuns: 1, cacheHitRuns: 2, noCallRuns: 1, costMicro: 400)]);

        var cost = Row(rows, "g1_cost_per_ai_action");
        cost.Denominator.ShouldBe(1m);
        cost.Value.ShouldBe(400m);
        Long(cost, "cache_hit_actions").ShouldBe(2);
        Long(cost, "no_call_actions").ShouldBe(1);
        Long(cost, "blocked_calls").ShouldBe(0);
    }

    [Fact]
    public void BlockedCallsAndBlockedRunsAreCountedApart()
    {
        var rows = GateMetricCalculator.ComputeG1(
            Window,
            [Counts(countedRuns: 1, blockedRuns: 1, blockedCalls: 3, costMicro: 900)]);

        var cost = Row(rows, "g1_cost_per_ai_action");
        cost.Denominator.ShouldBe(1m);
        cost.Value.ShouldBe(900m);
        Long(cost, "blocked_calls").ShouldBe(3);
        Long(cost, "no_call_actions").ShouldBe(1);
    }

    [Fact]
    public void UnmeteredCallMakesCostNull()
    {
        var rows = GateMetricCalculator.ComputeG1(Window, [Counts(countedRuns: 2, unmetered: 1, costMicro: 500)]);

        var cost = Row(rows, "g1_cost_per_ai_action");
        cost.Value.ShouldBeNull();
        cost.UnavailableReason.ShouldBe("incomplete_cost");
        cost.Numerator.ShouldBeNull();
        cost.Denominator.ShouldBe(2m);
        Long(cost, "unmetered_calls").ShouldBe(1);
    }

    [Fact]
    public void LedgerReconciliationGapIsIncompleteCost()
    {
        var rows = GateMetricCalculator.ComputeG1(Window, [Counts(countedRuns: 1, unreconciled: 1, costMicro: 300)]);

        var cost = Row(rows, "g1_cost_per_ai_action");
        cost.Value.ShouldBeNull();
        cost.UnavailableReason.ShouldBe("incomplete_cost");
        Long(cost, "unreconciled_calls").ShouldBe(1);
    }

    [Fact]
    public void ZeroCallsMeansNull()
    {
        var rows = GateMetricCalculator.ComputeG1(Window, [Counts(countedRuns: 1, blockedRuns: 1, costMicro: 0)]);

        var cost = Row(rows, "g1_cost_per_ai_action");
        cost.Denominator.ShouldBe(0m);
        cost.Value.ShouldBeNull();
        cost.UnavailableReason.ShouldBe("insufficient_sample");
    }
}
