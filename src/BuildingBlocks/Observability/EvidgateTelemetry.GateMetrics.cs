using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>
/// The gate metric snapshot counters: one per snapshot row written or failed, one per operator read.
/// Labels are closed vocabularies only — never a tenant, project, case or user identifier.
/// </summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Counter of gate metric snapshot rows written, by gate, metric and state.</summary>
    public const string GateMetricSnapshotWrittenMetricName = "gate_metric_snapshot_written_total";

    /// <summary>Counter of gate metric snapshot reads, by gate.</summary>
    public const string GateMetricReadMetricName = "gate_metric_read_total";

    private static readonly HashSet<string> GateMetricGates = new(StringComparer.Ordinal)
    {
        "g1",
        "g2",
        "g3",
        "all",
    };

    private static readonly HashSet<string> GateMetricNames = new(StringComparer.Ordinal)
    {
        "g1_active_teams",
        "g1_teams_three_weeks",
        "g1_weekly_return",
        "g1_usage_share",
        "g1_exports",
        "g1_cost_per_ai_action",
        "g2_three_of_three_share",
        "g3_drift_class_precision",
        "g3_proposal_acceptance_rate",
        "g3_false_repair_rate",
        "g3_adjudicated_proposals",
        "g3_adjudicated_false_repairs",
    };

    private static readonly HashSet<string> GateMetricStates = new(StringComparer.Ordinal)
    {
        "written",
        "failed",
    };

    private static readonly Counter<long> GateMetricSnapshotWritten = EvidgateMeter.Instance.CreateCounter<long>(
        GateMetricSnapshotWrittenMetricName,
        unit: "{snapshot}",
        description: "Gate metric snapshot rows written or failed, by closed gate, metric and state vocabularies. Never a tenant, project, case or user identifier.");

    private static readonly Counter<long> GateMetricRead = EvidgateMeter.Instance.CreateCounter<long>(
        GateMetricReadMetricName,
        unit: "{read}",
        description: "Operator gate metric reads, by closed gate vocabulary (g1, g2, g3 or all for an unfiltered page). Never a tenant, project, case or user identifier.");

    /// <summary>
    /// Counts one snapshot row outcome. Any value outside its closed set becomes <c>other</c>, so no
    /// caller-supplied value can become a metric dimension.
    /// </summary>
    /// <param name="gate">One of <c>g1</c>, <c>g2</c> or <c>g3</c>.</param>
    /// <param name="metric">One of the closed gate metric names.</param>
    /// <param name="state">One of <c>written</c> or <c>failed</c>.</param>
    public static void RecordGateMetricSnapshotWritten(string gate, string metric, string state) =>
        GateMetricSnapshotWritten.Add(
            1,
            new KeyValuePair<string, object?>("gate", GateMetricGates.Contains(gate) ? gate : "other"),
            new KeyValuePair<string, object?>("metric", GateMetricNames.Contains(metric) ? metric : "other"),
            new KeyValuePair<string, object?>("state", GateMetricStates.Contains(state) ? state : "other"));

    /// <summary>Counts one operator read of a gate metric report or page.</summary>
    /// <param name="gate">One of <c>g1</c>, <c>g2</c>, <c>g3</c> or <c>all</c> for an unfiltered page.</param>
    public static void RecordGateMetricRead(string gate) =>
        GateMetricRead.Add(
            1,
            new KeyValuePair<string, object?>("gate", GateMetricGates.Contains(gate) ? gate : "all"));
}
