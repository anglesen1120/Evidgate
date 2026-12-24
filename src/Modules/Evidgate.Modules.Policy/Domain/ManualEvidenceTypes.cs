using System.Text.Json.Serialization;

namespace Evidgate.Modules.Policy.Domain;

/// <summary>The values of the policy body's <c>release_evidence</c>; absent means <see cref="Automated"/>.</summary>
internal static class ReleaseEvidenceModes
{
    internal const string Automated = "automated";

    internal const string Manual = "manual";

    internal const string Both = "both";
}

/// <summary>One revision as the decision stores and serves it: ids, hash, status and reason codes only.</summary>
internal sealed record ManualRevisionInput(Guid ManualRunId, Guid RevisionId, string ContentHash, string Status, IReadOnlyList<string> Reasons)
{
    [JsonPropertyName("manual_run_id")]
    public Guid ManualRunId { get; } = ManualRunId;

    [JsonPropertyName("manual_evidence_revision_id")]
    public Guid RevisionId { get; } = RevisionId;

    [JsonPropertyName("content_hash")]
    public string ContentHash { get; } = ContentHash;

    [JsonPropertyName("status")]
    public string Status { get; } = Status;

    [JsonPropertyName("reasons")]
    public IReadOnlyList<string> Reasons { get; } = Reasons;
}

/// <summary>One required case of the stored inputs.</summary>
internal sealed record ManualRequiredInput(Guid CaseId, Guid? VersionId)
{
    [JsonPropertyName("manual_test_case_id")]
    public Guid CaseId { get; } = CaseId;

    [JsonPropertyName("authoring_version_id")]
    public Guid? VersionId { get; } = VersionId;
}

/// <summary>The stored <c>manual_inputs</c> document; everything that can change the manual side of a decision.</summary>
internal sealed record ManualInputsDocument(
    string? SelectorHash,
    bool SelectorResolved,
    bool BoundExceeded,
    IReadOnlyList<ManualRequiredInput> RequiredCases,
    IReadOnlyList<ManualRevisionInput> Revisions)
{
    [JsonPropertyName("selector_hash")]
    public string? SelectorHash { get; } = SelectorHash;

    [JsonPropertyName("selector_resolved")]
    public bool SelectorResolved { get; } = SelectorResolved;

    [JsonPropertyName("bound_exceeded")]
    public bool BoundExceeded { get; } = BoundExceeded;

    [JsonPropertyName("required_cases")]
    public IReadOnlyList<ManualRequiredInput> RequiredCases { get; } = RequiredCases;

    [JsonPropertyName("revisions")]
    public IReadOnlyList<ManualRevisionInput> Revisions { get; } = Revisions;
}

/// <summary>The manual side of one release decision.</summary>
internal sealed record ManualAggregate(ManualInputsDocument Inputs, string Completeness, string Decision, IReadOnlyList<string> Reasons)
{
    public ManualInputsDocument Inputs { get; } = Inputs;

    public string Completeness { get; } = Completeness;

    public string Decision { get; } = Decision;

    public IReadOnlyList<string> Reasons { get; } = Reasons;
}
