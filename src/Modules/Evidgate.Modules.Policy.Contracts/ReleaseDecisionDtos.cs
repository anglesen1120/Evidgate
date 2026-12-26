using System.Text.Json.Serialization;

namespace Evidgate.Modules.Policy.Contracts;

/// <summary>One component of a stored release aggregate, as <c>GET /v1/releases/{id}/decision</c> serves it.</summary>
/// <param name="ComponentId">The release component's key.</param>
/// <param name="RunId">The run the component's verdict came from; null while the component is missing.</param>
/// <param name="EvidenceRevision">The frozen revision that run's verdict judged; null while missing.</param>
/// <param name="Status"><c>evaluated</c> when a bound, digest-matching run has a live verdict, otherwise <c>missing</c>.</param>
/// <param name="DecisionValue">The run's verdict (<c>PASS</c>, <c>FAIL</c>, <c>INCONCLUSIVE</c>); null while missing.</param>
/// <param name="Reasons">The closed component reason codes, verbatim.</param>
public sealed record ReleaseComponentDecision(
    string ComponentId,
    Guid? RunId,
    int? EvidenceRevision,
    string Status,
    [property: JsonPropertyName("decision")] string? DecisionValue,
    IReadOnlyList<string> Reasons)
{
    // The members below describe the evidence at read time. The route fills them; the stored row holds none of them.

    /// <summary>Completeness of the evaluation used; null when the component used none.</summary>
    public string? Completeness { get; init; }

    /// <summary>Outcome of the evaluation used; null when the component used none.</summary>
    public string? Outcome { get; init; }

    /// <summary>Policy hash of the evaluation used; null when the component used none.</summary>
    public string? PolicyHash { get; init; }

    /// <summary>One <see cref="ReleaseEvidenceState"/> word.</summary>
    public string? EvidenceState { get; init; }

    /// <summary>When the used evidence revision was frozen; null when the component used none.</summary>
    public DateTimeOffset? EvidenceAt { get; init; }

    /// <summary>The end of the window in which the run still accepts late results; null when no window is open.</summary>
    public DateTimeOffset? LateUntil { get; init; }
}

/// <summary>
/// The closed values of <see cref="ReleaseComponentDecision.EvidenceState"/>. When several are true the first of
/// <see cref="RunCanceled"/>, <see cref="NotEvaluated"/>, <see cref="NewerEvidence"/>, <see cref="PredatesBuild"/> is served.
/// </summary>
public static class ReleaseEvidenceState
{
    /// <summary>The decision rests on the run's newest evidence, and none of the states below applies.</summary>
    public const string Current = "current";

    /// <summary>The run has a newer evaluated revision than the one the decision used.</summary>
    public const string NewerEvidence = "newer_evidence";

    /// <summary>The run's newest revision has no evaluation yet, or the run has frozen none.</summary>
    public const string NotEvaluated = "not_evaluated";

    /// <summary>The run is canceled.</summary>
    public const string RunCanceled = "run_canceled";

    /// <summary>The run ended before the release recorded this component's build digest.</summary>
    public const string PredatesBuild = "predates_build";

    /// <summary>The decision names no run for this component.</summary>
    public const string NoRun = "no_run";
}

/// <summary>One frozen manual evidence revision of a stored aggregate: ids, hash, status and codes only.</summary>
/// <param name="ManualRunId">The closed manual run.</param>
/// <param name="ManualEvidenceRevisionId">The revision that froze it.</param>
/// <param name="ContentHash">The revision's content hash.</param>
/// <param name="Status"><c>counted</c>, <c>superseded</c> or <c>mismatch</c>.</param>
/// <param name="Reasons">The closed manual reason codes, verbatim.</param>
public sealed record ReleaseManualInput(
    Guid ManualRunId,
    Guid ManualEvidenceRevisionId,
    string ContentHash,
    string Status,
    IReadOnlyList<string> Reasons);

/// <summary>
/// The one body of <c>GET /v1/releases/{id}/decision</c>. A release that has no stored aggregate yet answers
/// <c>status: pending</c> with every other member null: no verdict is invented, and "pending" is a read projection, never a
/// stored state.
/// </summary>
/// <param name="Status"><see cref="ReleaseDecisionStatus.Pending"/> or <see cref="ReleaseDecisionStatus.Aggregated"/>.</param>
/// <param name="DecisionValue"><c>PASS</c>, <c>FAIL</c> or <c>INCONCLUSIVE</c>; null without a stored row (00 §7 keeps decisions UPPER_CASE, so pending is the <c>status</c>).</param>
/// <param name="ReleaseId">The release asked about.</param>
/// <param name="Id">The stored <c>release_decision</c> row every other member was copied from; null while pending.</param>
/// <param name="PolicyRevisionId">The policy revision the aggregate is stored under; null while pending.</param>
/// <param name="Completeness"><c>complete</c> only when every component is evaluated; null while pending.</param>
/// <param name="Reasons">Distinct component and release-level reason codes; null while pending.</param>
/// <param name="Components">One entry per declared component, in component-key order; null while pending.</param>
/// <param name="ManualInputs">The manual evidence revisions the aggregate used; empty for an automated aggregate, null while pending.</param>
/// <param name="InputsHash">The content address of the aggregated inputs; null while pending.</param>
/// <param name="CreatedAt">When the row was stored; null while pending.</param>
public sealed record ReleaseDecision(
    string Status,
    [property: JsonPropertyName("decision")] string? DecisionValue,
    Guid ReleaseId,
    Guid? Id,
    Guid? PolicyRevisionId,
    string? Completeness,
    IReadOnlyList<string>? Reasons,
    IReadOnlyList<ReleaseComponentDecision>? Components,
    IReadOnlyList<ReleaseManualInput>? ManualInputs,
    string? InputsHash,
    DateTimeOffset? CreatedAt)
{
    /// <summary>A release with no stored aggregate.</summary>
    /// <param name="releaseId">The release asked about.</param>
    public static ReleaseDecision Pending(Guid releaseId) =>
        new(ReleaseDecisionStatus.Pending, null, releaseId, null, null, null, null, null, null, null, null);
}

/// <summary>The newest stored decision of one release, reduced to what a list row shows.</summary>
/// <param name="ReleaseId">The release.</param>
/// <param name="DecisionValue"><c>PASS</c>, <c>FAIL</c> or <c>INCONCLUSIVE</c>.</param>
/// <param name="Completeness"><c>complete</c> or <c>incomplete</c>.</param>
public sealed record ReleaseDecisionSummary(Guid ReleaseId, string DecisionValue, string Completeness);

/// <summary>The two values of <see cref="ReleaseDecision.Status"/>.</summary>
public static class ReleaseDecisionStatus
{
    /// <summary>No aggregate row exists yet.</summary>
    public const string Pending = "pending";

    /// <summary>The body was copied from one stored aggregate row.</summary>
    public const string Aggregated = "aggregated";
}
