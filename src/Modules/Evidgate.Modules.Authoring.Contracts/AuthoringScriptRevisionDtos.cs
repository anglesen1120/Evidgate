using System.Text.Json.Serialization;

namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>
/// The script text of one generated script, served under <c>no-store</c> to a member who may read the project's
/// authoring content. The content is the stored bytes, never re-rendered.
/// </summary>
/// <param name="ScriptId">The script the content belongs to.</param>
/// <param name="ContentHash">The content address of <paramref name="Content"/>.</param>
/// <param name="Content">The stored Playwright script text.</param>
public sealed record GeneratedScriptContentDto(Guid ScriptId, string ContentHash, string Content)
{
    /// <summary>The script's row version, sent as the <c>ETag</c>; never serialised into the body.</summary>
    [JsonIgnore]
    public int Version { get; init; }
}

/// <summary>
/// The approved revision of one generated script as a run reads it: the stored bytes, their content address and the
/// approval time. A draft has none, so it is never served.
/// </summary>
/// <param name="ContentHash">The <c>sha256:&lt;64 lowercase hex&gt;</c> of <paramref name="Content"/>.</param>
/// <param name="ApprovedAt">When the revision was stored.</param>
/// <param name="Content">The approved Playwright script text, exactly as stored.</param>
public sealed record ApprovedScriptRevisionDto(string ContentHash, DateTimeOffset ApprovedAt, string Content);

/// <summary>The body of <c>POST /v1/projects/{p}/generated-scripts/{s}/approve</c>: the hash of the text the reviewer read.</summary>
/// <param name="ContentHash">The <c>sha256:&lt;64 lowercase hex&gt;</c> of the script content.</param>
public sealed record ApproveGeneratedScriptRequest(string ContentHash);

/// <summary>The answer of an approval: the revision row, its identity and who approved it when.</summary>
/// <param name="ScriptId">The approved script.</param>
/// <param name="RevisionId">The immutable revision row.</param>
/// <param name="ContentHash">The approved content address.</param>
/// <param name="LintState">The lint state stored on the revision, one of <c>passed</c> or <c>unavailable</c>.</param>
/// <param name="ApprovedBy">The membership that approved the revision.</param>
/// <param name="ApprovedAt">When the revision was stored.</param>
public sealed record ApproveGeneratedScriptResponse(
    Guid ScriptId,
    Guid RevisionId,
    string ContentHash,
    string LintState,
    Guid ApprovedBy,
    DateTimeOffset ApprovedAt);

/// <summary>
/// The revision summary of a script detail: <c>none</c> until a reviewer approved the script, then the stored
/// revision's hash, approval time and lint state.
/// </summary>
/// <param name="State">One of <c>none</c> or <c>approved</c>.</param>
/// <param name="ContentHash">The approved content hash, omitted when <paramref name="State"/> is <c>none</c>.</param>
/// <param name="ApprovedAt">When it was approved, omitted when <paramref name="State"/> is <c>none</c>.</param>
/// <param name="LintState">The approved lint state, omitted when <paramref name="State"/> is <c>none</c>.</param>
public sealed record ScriptRevisionSummaryDto(
    string State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ContentHash,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ApprovedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LintState);
