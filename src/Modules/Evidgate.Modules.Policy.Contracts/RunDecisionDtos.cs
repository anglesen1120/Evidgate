using System.Text.Json.Serialization;

namespace Evidgate.Modules.Policy.Contracts;

/// <summary>
/// The one body of <c>GET /v1/runs/{r}/decision</c>, served for an evaluated run and a pending one alike: every member is
/// written even when it is null, because a pending run must never read as a verdict and an absent member would be
/// indistinguishable from a malformed answer.
/// </summary>
/// <param name="Status"><c>pending</c> until a <c>live</c> evaluation row exists, then <c>evaluated</c>.</param>
/// <param name="DecisionValue">
/// The row's verdict (<c>PASS</c>, <c>FAIL</c>, <c>INCONCLUSIVE</c>) or null. Renamed here because a member may not carry
/// its own type's name; the wire name stays <c>decision</c>.
/// </param>
/// <param name="EvaluationId">The <c>evaluation.id</c> every other evaluated member was copied from.</param>
/// <param name="EvidenceRevision">The frozen revision that row judged, the same number the evidence-revision list reports.</param>
/// <param name="Completeness">The revision's completeness as the verdict recorded it.</param>
/// <param name="Outcome">What the required scope's results said.</param>
/// <param name="Missing">
/// The closed reason codes behind an incomplete verdict, verbatim; null while pending rather than an empty list, which would
/// read as "nothing is missing".
/// </param>
/// <param name="Reasons">The closed decision reason codes, verbatim; null while pending.</param>
/// <param name="PolicyHash">The content address of the policy revision the verdict was reached under.</param>
/// <param name="ManifestHash">The content address of the manifest the run froze.</param>
/// <param name="EvaluatorVersion">The evaluator that produced the verdict.</param>
/// <param name="Mode">
/// The stored slot of the row this was copied from: always <c>live</c>, because a <c>shadow</c> evaluation is a second
/// opinion and is never served here.
/// </param>
/// <param name="Url">The deployment's run-detail page, or null when it has no public base URL to build one from.</param>
/// <param name="RunState">
/// The run's current <c>state</c> (<c>created</c>, <c>queued</c>, <c>running</c>, <c>collecting</c>, <c>complete</c>,
/// <c>incomplete</c> or <c>canceled</c>), filled for pending and evaluated runs alike: it is the run's row, not the
/// evaluation row, and the CLI polls it to stop the tests of a canceled run.
/// </param>
public sealed record Decision(
    string Status,
    [property: JsonPropertyName("decision")] string? DecisionValue,
    Guid? EvaluationId,
    int? EvidenceRevision,
    string? Completeness,
    string? Outcome,
    IReadOnlyList<string>? Missing,
    IReadOnlyList<string>? Reasons,
    string? PolicyHash,
    string? ManifestHash,
    string? EvaluatorVersion,
    string? Mode,
    string? Url,
    [property: JsonPropertyName("run_state")] string? RunState)
{
    /// <summary>
    /// The newest frozen revision of the run when it is above <see cref="EvidenceRevision"/>, so this answer no longer
    /// covers all the evidence; null otherwise, and null while pending.
    /// </summary>
    public int? NewerEvidenceRevision { get; init; }

    /// <summary>
    /// A run with no <c>live</c> evaluation row yet: no verdict and no value invented in its place. The run page exists
    /// before a decision does, so <paramref name="url"/> is still carried, beside the run's own state.
    /// </summary>
    public static Decision Pending(string? url, string? runState) =>
        new(DecisionStatus.Pending, null, null, null, null, null, null, null, null, null, null, null, url, runState);
}

/// <summary>The two values of <see cref="Decision.Status"/>: whether a <c>live</c> evaluation row exists for the run.</summary>
public static class DecisionStatus
{
    /// <summary>No <c>live</c> evaluation row yet; every evaluation-derived member is null.</summary>
    public const string Pending = "pending";

    /// <summary>The body was copied from one <c>live</c> evaluation row.</summary>
    public const string Evaluated = "evaluated";
}
