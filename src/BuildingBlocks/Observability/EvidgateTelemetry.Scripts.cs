using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>
/// The generated-script counters, in their own file so the workflow instruments stay readable.
/// </summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Counter of script revisions stored, tagged by the closed revision state vocabulary.</summary>
    public const string ScriptRevisionsMetricName = "evidgate_script_revisions_total";

    /// <summary>Counter of script stability refreshes that wrote evidence or moved the state, by signal.</summary>
    public const string ScriptStabilityMetricName = "evidgate_script_stability_total";

    private static readonly HashSet<string> ScriptRevisionStates = new(StringComparer.Ordinal)
    {
        "approved",
    };

    private static readonly HashSet<string> ScriptStabilitySignals = new(StringComparer.Ordinal)
    {
        "stable",
        "unstable",
        "insufficient",
        "no_evidence",
    };

    private static readonly Counter<long> ScriptRevisions = EvidgateMeter.Instance.CreateCounter<long>(
        ScriptRevisionsMetricName,
        unit: "{revision}",
        description: "Generated script revisions stored, counted after the transaction commits, by revision state (approved). Never a script id, a case id, a hash or any script text.");

    private static readonly Counter<long> ScriptStability = EvidgateMeter.Instance.CreateCounter<long>(
        ScriptStabilityMetricName,
        unit: "{evaluation}",
        description: "Script stability refreshes that wrote evidence or moved the state, counted after the transaction commits, by signal (stable, unstable, insufficient, no_evidence). Never a script id, a run id, a hash or any script text.");

    /// <summary>
    /// Counts one committed revision. A value outside its closed set becomes <c>other</c>, so a revision path never
    /// throws and no caller-supplied value can become a metric dimension.
    /// </summary>
    /// <param name="revisionState">One of <c>approved</c>.</param>
    public static void RecordScriptRevisionApproved(string revisionState) =>
        ScriptRevisions.Add(
            1,
            new KeyValuePair<string, object?>("revision_state", ScriptRevisionStates.Contains(revisionState) ? revisionState : "other"));

    /// <summary>
    /// Counts one committed stability refresh that wrote evidence or moved the script state. A signal outside its
    /// closed set becomes <c>other</c>, so no caller-supplied value can become a metric dimension.
    /// </summary>
    /// <param name="signal">One of <c>stable</c>, <c>unstable</c>, <c>insufficient</c>, <c>no_evidence</c>.</param>
    public static void RecordScriptStability(string signal) =>
        ScriptStability.Add(
            1,
            new KeyValuePair<string, object?>("signal", ScriptStabilitySignals.Contains(signal) ? signal : "other"));
}
