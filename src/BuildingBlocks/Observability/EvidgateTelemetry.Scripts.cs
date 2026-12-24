using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>
/// The generated-script revision counter, in its own file so the workflow instruments stay readable.
/// </summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Counter of script revisions stored, tagged by the closed revision state vocabulary.</summary>
    public const string ScriptRevisionsMetricName = "evidgate_script_revisions_total";

    private static readonly HashSet<string> ScriptRevisionStates = new(StringComparer.Ordinal)
    {
        "approved",
    };

    private static readonly Counter<long> ScriptRevisions = EvidgateMeter.Instance.CreateCounter<long>(
        ScriptRevisionsMetricName,
        unit: "{revision}",
        description: "Generated script revisions stored, counted after the transaction commits, by revision state (approved). Never a script id, a case id, a hash or any script text.");

    /// <summary>
    /// Counts one committed revision. A value outside its closed set becomes <c>other</c>, so a revision path never
    /// throws and no caller-supplied value can become a metric dimension.
    /// </summary>
    /// <param name="revisionState">One of <c>approved</c>.</param>
    public static void RecordScriptRevisionApproved(string revisionState) =>
        ScriptRevisions.Add(
            1,
            new KeyValuePair<string, object?>("revision_state", ScriptRevisionStates.Contains(revisionState) ? revisionState : "other"));
}
