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
internal sealed record ManualRevisionInput(
    [property: JsonPropertyName("manual_run_id")] Guid ManualRunId,
    [property: JsonPropertyName("manual_evidence_revision_id")] Guid RevisionId,
    [property: JsonPropertyName("content_hash")] string ContentHash,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("reasons")] IReadOnlyList<string> Reasons);

/// <summary>One required case of the stored inputs.</summary>
internal sealed record ManualRequiredInput(
    [property: JsonPropertyName("manual_test_case_id")] Guid CaseId,
    [property: JsonPropertyName("authoring_version_id")] Guid? VersionId);

/// <summary>The stored <c>manual_inputs</c> document; everything that can change the manual side of a decision.</summary>
internal sealed record ManualInputsDocument(
    [property: JsonPropertyName("selector_hash")] string? SelectorHash,
    [property: JsonPropertyName("selector_resolved")] bool SelectorResolved,
    [property: JsonPropertyName("bound_exceeded")] bool BoundExceeded,
    [property: JsonPropertyName("required_cases")] IReadOnlyList<ManualRequiredInput> RequiredCases,
    [property: JsonPropertyName("revisions")] IReadOnlyList<ManualRevisionInput> Revisions);

/// <summary>The manual side of one release decision.</summary>
internal sealed record ManualAggregate(
    ManualInputsDocument Inputs,
    string Completeness,
    string Decision,
    IReadOnlyList<string> Reasons);
