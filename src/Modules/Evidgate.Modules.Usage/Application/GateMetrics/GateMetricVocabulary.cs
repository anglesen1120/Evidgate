namespace Evidgate.Modules.Usage.Application.GateMetrics;

/// <summary>
/// The closed v1 vocabularies of the gate metric snapshot store: gates, metrics, unavailable reasons and
/// the recorded_by constant. The migration's check constraints mirror these lists; a new value bumps
/// <see cref="MetricVersion"/> rather than editing stored rows.
/// </summary>
internal static class GateMetricVocabulary
{
    /// <summary>Current metric definition version written on every snapshot row.</summary>
    public const int MetricVersion = 1;

    /// <summary>The constant stamped inside the writer, never accepted from a caller.</summary>
    public const string RecordedBy = "gate_metrics_snapshot";

    /// <summary>The closed gate list.</summary>
    public static readonly string[] Gates = ["g1", "g2", "g3"];

    /// <summary>The closed metric vocabulary.</summary>
    public static readonly string[] Metrics =
    [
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
    ];

    /// <summary>The six G1 metrics the daily job writes.</summary>
    public static readonly string[] G1Metrics =
    [
        "g1_active_teams",
        "g1_teams_three_weeks",
        "g1_weekly_return",
        "g1_usage_share",
        "g1_exports",
        "g1_cost_per_ai_action",
    ];

    /// <summary>The closed unavailable-reason vocabulary.</summary>
    public static readonly string[] UnavailableReasons =
    [
        "insufficient_sample",
        "incomplete_cost",
        "export_not_recorded",
        "not_computed",
        "corpus_unbuilt",
        "adjudication_missing",
        "no_shipped_scripts",
        "threshold_owner_decision_open",
    ];

    /// <summary>True when <paramref name="gate"/> is in the closed gate list.</summary>
    public static bool IsGate(string? gate) => gate is not null && Gates.Contains(gate, StringComparer.Ordinal);

    /// <summary>True when <paramref name="metric"/> is in the closed metric vocabulary.</summary>
    public static bool IsMetric(string? metric) => metric is not null && Metrics.Contains(metric, StringComparer.Ordinal);
}
