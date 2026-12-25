using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>
/// The incident recorder's creation counter, kept in its own file so the metric vocabulary stays readable: how many
/// incidents the worker opened from verified failures, which an operator watches as a rate.
/// </summary>
public static partial class EvidgateTelemetry
{
    /// <summary>
    /// Counter of incidents created from a frozen evidence revision. It carries no tag at all: never an org, project,
    /// run or incident id, an attempt payload or an error text.
    /// </summary>
    public const string IncidentCreatedMetricName = "evidgate_incident_created_total";

    private static readonly Counter<long> IncidentCreated = EvidgateMeter.Instance.CreateCounter<long>(
        IncidentCreatedMetricName,
        unit: "{incident}",
        description: "Incidents created from a frozen evidence revision, counted once per new incident after its transaction commits. Carries no label.");

    /// <summary>Counts newly created incidents; a repeat that attaches to existing incidents adds nothing.</summary>
    /// <param name="created">How many incidents the committed transaction inserted.</param>
    public static void RecordIncidentCreated(int created)
    {
        if (created > 0)
        {
            IncidentCreated.Add(created);
        }
    }

    /// <summary>
    /// Counter of incident labels given, by closed label and closed source. Observability cannot reference the Healing
    /// module, so the two vocabularies live here; anything outside them collapses to <c>other</c>. Never an org,
    /// project, run or incident id, a locator value, an error text or a rule id.
    /// </summary>
    public const string IncidentLabeledMetricName = "evidgate_incident_labeled_total";

    private static readonly HashSet<string> IncidentLabelLabels = new(StringComparer.Ordinal)
    {
        "product_defect",
        "test_drift",
        "environment",
        "data_issue",
        "unknown",
    };

    private static readonly HashSet<string> IncidentLabelSources = new(StringComparer.Ordinal)
    {
        "rule",
        "model",
        "human",
    };

    private static readonly Counter<long> IncidentLabeled = EvidgateMeter.Instance.CreateCounter<long>(
        IncidentLabeledMetricName,
        unit: "{label}",
        description: "Incident labels stored, counted once after the transaction commits, by closed label (product_defect, test_drift, environment, data_issue, unknown) and source (rule, model, human). Never an id, a locator value or an error text.");

    /// <summary>
    /// Counts one stored incident label. An unknown label or source collapses to <c>other</c>, so a bad call site can
    /// neither throw nor widen the tag vocabulary.
    /// </summary>
    /// <param name="label">A stored triage label, such as <c>test_drift</c> or <c>unknown</c>.</param>
    /// <param name="source">One of <c>rule</c>, <c>model</c> or <c>human</c>.</param>
    public static void RecordIncidentLabeled(string label, string source) =>
        IncidentLabeled.Add(
            1,
            new KeyValuePair<string, object?>("label", IncidentLabelLabels.Contains(label) ? label : "other"),
            new KeyValuePair<string, object?>("source", IncidentLabelSources.Contains(source) ? source : "other"));
}
