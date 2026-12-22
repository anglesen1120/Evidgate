using System.Text.RegularExpressions;
using Evidgate.Modules.Usage.Application.GateMetrics;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The closed vocabularies the producers emit must match the migration's check lists.</summary>
public sealed class GateMetricVocabularyTests
{
    private static readonly string Migration = File.ReadAllText(
        Path.Combine(RepositoryPaths.RepoRoot, "migrations", "0155_usage_gate_metric_snapshot.sql"));

    private static string[] QuotedTokens(string start, string end)
    {
        var from = Migration.IndexOf(start, StringComparison.Ordinal);
        from.ShouldBeGreaterThanOrEqualTo(0, $"missing marker '{start}' in the migration");
        var to = Migration.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        to.ShouldBeGreaterThan(from, $"missing end marker '{end}' after '{start}'");
        return Regex.Matches(Migration[(from + start.Length)..to], "'([^']+)'")
            .Select(match => match.Groups[1].Value)
            .ToArray();
    }

    private static string[] CheckedGates() =>
        QuotedTokens("constraint gate_metric_snapshot_gate_check check (gate in (", "))");

    private static string[] CheckedMetrics() =>
        QuotedTokens("constraint gate_metric_snapshot_metric_check check (metric in (", "))");

    private static string[] CheckedReasons() =>
        QuotedTokens("constraint gate_metric_snapshot_unavailable_reason_check check (", "))")
            .Where(token => token != "unavailable_reason")
            .ToArray();

    [Fact]
    public void EveryEmittedMetricIsInTheCheck()
    {
        var checkedMetrics = CheckedMetrics();

        checkedMetrics.ShouldBe(GateMetricVocabulary.Metrics, ignoreOrder: true);
        CheckedGates().ShouldBe(GateMetricVocabulary.Gates, ignoreOrder: true);

        var rows = GateMetricCalculator.ComputeG1(
            new GateMetricWindow(new DateOnly(2024, 12, 9), new DateOnly(2025, 1, 13)),
            [new GateMetricOrgCounts([new DateOnly(2024, 12, 9)], 1, 0, 0, 1, 1, 0, 10, 0, 0, 0, 0, 0)]);

        foreach (var row in rows)
        {
            checkedMetrics.ShouldContain(row.Metric);
        }
    }

    [Fact]
    public void EveryEmittedReasonIsInTheCheck()
    {
        var checkedReasons = CheckedReasons();

        checkedReasons.ShouldBe(GateMetricVocabulary.UnavailableReasons, ignoreOrder: true);

        var window = new GateMetricWindow(new DateOnly(2024, 12, 9), new DateOnly(2025, 1, 13));
        var rows = GateMetricCalculator.ComputeG1(
            window,
            [new GateMetricOrgCounts([], 1, 0, 0, 0, 0, 0, 100, 1, 0, 0, 1, 0)]);

        foreach (var reason in rows.Select(row => row.UnavailableReason).Where(reason => reason is not null))
        {
            checkedReasons.ShouldContain(reason!);
        }
    }

    [Fact]
    public void ClauseTextsAreQuotedFromThePhaseGatesSection()
    {
        var phaseGates = File.ReadAllText(Path.Combine(RepositoryPaths.RepoRoot, "plans", "13-product-phases.md"));
        var start = phaseGates.IndexOf("### 4.3 Phase gates", StringComparison.Ordinal);
        var end = phaseGates.IndexOf("### 4.4", start, StringComparison.Ordinal);
        var section = phaseGates[start..end];

        foreach (var text in new[]
        {
            GateMetricClauses.G1Go,
            GateMetricClauses.G1Stop,
            GateMetricClauses.G2Go,
            GateMetricClauses.G2Stop,
            GateMetricClauses.G3Go,
            GateMetricClauses.G3Stop,
        })
        {
            section.ShouldContain(text);
        }
    }
}
