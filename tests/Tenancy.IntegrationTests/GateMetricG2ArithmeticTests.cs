using System.Text.Json;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Usage.Application.GateMetrics;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Unit tests of the pure G2 arithmetic and the clause that compares it.</summary>
public sealed class GateMetricG2ArithmeticTests
{
    private static readonly GateMetricWindow Window = new(new DateOnly(2024, 12, 9), new DateOnly(2025, 1, 13));

    private static AuthoringScriptStabilityFacts Org(long approved, long stable) => new(approved, stable);

    [Fact]
    public void ComputeG2_NoApprovedLineage_IsNoShippedScriptsWithNullNumbers()
    {
        foreach (var orgs in new[] { Array.Empty<AuthoringScriptStabilityFacts>(), [Org(0, 0)] })
        {
            var row = GateMetricCalculator.ComputeG2(Window, orgs);

            row.UnavailableReason.ShouldBe("no_shipped_scripts");
            row.Value.ShouldBeNull();
            row.Numerator.ShouldBeNull();
            row.Denominator.ShouldBeNull();
        }
    }

    [Fact]
    public void ComputeG2_OneBelowTheFloor_PublishesCountsAndNoShare()
    {
        var row = GateMetricCalculator.ComputeG2(Window, [Org(5, 5), Org(4, 4)]);

        row.UnavailableReason.ShouldBe("insufficient_sample");
        row.Value.ShouldBeNull();
        row.Numerator.ShouldBe(9m);
        row.Denominator.ShouldBe(9m);
        row.SampleCounts["sample_floor"].ShouldBe(GateMetricCalculator.G2SampleFloor);
    }

    [Theory]
    [InlineData(7, 70, true)]
    [InlineData(6, 60, false)]
    public void ComputeG2_AtTheFloor_IsAPercentTheClauseComparesWithSeventy(long stable, int percent, bool met)
    {
        var row = GateMetricCalculator.ComputeG2(Window, [Org(6, stable - 2), Org(4, 2)]);

        row.Gate.ShouldBe("g2");
        row.Metric.ShouldBe("g2_three_of_three_share");
        row.UnavailableReason.ShouldBeNull();
        row.Value.ShouldBe(percent);
        row.PeriodStart.ShouldBe(Window.Start);
        row.PeriodEnd.ShouldBe(Window.End);
        var stored = new GateMetricSnapshotReadRow(
            row.Id, row.Gate, row.Metric, row.PeriodStart, row.PeriodEnd, row.Numerator, row.Denominator, row.Value,
            row.UnavailableReason, default(JsonElement), row.MetricVersion, DateTimeOffset.UnixEpoch, "gate_metrics_snapshot");
        var clause = GateMetricClauses.For("g2", [stored])[0];
        clause.Observed.ShouldBe(percent);
        clause.Result.ShouldBe(met);
        clause.Note.ShouldBe(GateMetricClauses.G2ShareDefinition);
    }
}
