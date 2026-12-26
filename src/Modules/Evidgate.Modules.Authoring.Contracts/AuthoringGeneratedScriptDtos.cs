using System.Text.Json.Serialization;

namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>The answer of <c>POST /v1/projects/{p}/generated-scripts/context</c>: everything a session needs to start.</summary>
/// <param name="OrgId">The organization of the caller; the script id derivation includes it.</param>
/// <param name="ManualCase">The approved case version the script is generated from.</param>
/// <param name="Environment">The environment's current revision and approved origins.</param>
/// <param name="Caps">The exploration caps in force.</param>
/// <param name="Capture">What the project lets a session store beside the script.</param>
public sealed record ScriptGenerationContextResponse(
    Guid OrgId,
    ScriptGenerationCaseDto ManualCase,
    ScriptGenerationEnvironmentDto Environment,
    ScriptGenerationCapsDto Caps,
    ScriptGenerationCaptureDto Capture);

/// <summary>The page files a generation session may store with its script.</summary>
/// <param name="A11ySnapshot">True when the project captures page outlines.</param>
/// <param name="Screenshot">True only when the project's own policy switches screenshots on.</param>
/// <param name="MaxFiles">Files one script may hold.</param>
/// <param name="MaxScreenshots">Screenshots one session takes at most.</param>
public sealed record ScriptGenerationCaptureDto(
    [property: JsonPropertyName("a11y_snapshot")] bool A11ySnapshot,
    bool Screenshot,
    int MaxFiles,
    int MaxScreenshots);

/// <summary>The approved case of a generation context: its identity and the steps of the approved version only.</summary>
/// <param name="Id">The manual test case.</param>
/// <param name="Code">Its immutable code.</param>
/// <param name="Title">Its title.</param>
/// <param name="VersionNo">The approved version number.</param>
/// <param name="TestCaseId">The linked catalog case when exactly one live link exists.</param>
/// <param name="AnnotationId">That case's <c>annotation_id</c>: the value a script carries as <c>evidgate.id</c>.</param>
/// <param name="Steps">The steps of the approved version: number, action and expected only.</param>
public sealed record ScriptGenerationCaseDto(
    Guid Id,
    string Code,
    string Title,
    int VersionNo,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? TestCaseId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? AnnotationId,
    IReadOnlyList<ScriptGenerationStepDto> Steps);

/// <summary>One step of the approved case version as the context route returns it. The only place step text leaves the server.</summary>
/// <param name="No">The 1-based step number.</param>
/// <param name="Action">The step action text.</param>
/// <param name="Expected">The expected result text.</param>
public sealed record ScriptGenerationStepDto(int No, string Action, string Expected);

/// <summary>The environment of a generation context.</summary>
/// <param name="Key">The environment key.</param>
/// <param name="BaseUrl">The base URL the session starts at.</param>
/// <param name="RevisionHash">The revision hash the base URL came from.</param>
/// <param name="AllowedOrigins">The distinct origins of every stored base URL.</param>
public sealed record ScriptGenerationEnvironmentDto(
    string Key,
    string BaseUrl,
    string RevisionHash,
    IReadOnlyList<string> AllowedOrigins);

/// <summary>The exploration caps of a generation session.</summary>
/// <param name="Pages">Pages the session may visit.</param>
/// <param name="Steps">Steps one generated script may carry.</param>
/// <param name="Seconds">Wall-clock seconds of one session.</param>
/// <param name="DomBytes">Bytes of one captured DOM.</param>
public sealed record ScriptGenerationCapsDto(int Pages, int Steps, int Seconds, int DomBytes);

/// <summary>The locator of one bound step.</summary>
/// <param name="Strategy">One of <c>role</c>, <c>label</c>, <c>testid</c>, <c>text</c>, <c>css</c>.</param>
/// <param name="Value">The selector fragment or ARIA role.</param>
/// <param name="Name">The accessible name or test id; present for a <c>role</c> locator only.</param>
public sealed record ScriptLocatorDto(
    string Strategy,
    string Value,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name);

/// <summary>The pre-action target check of one bound step; every member is true.</summary>
/// <param name="Exists">The target exists.</param>
/// <param name="Unique">The locator matched exactly one element.</param>
/// <param name="Visible">The target is visible.</param>
/// <param name="Enabled">The target is enabled.</param>
public sealed record ScriptPreActionCheckDto(bool Exists, bool Unique, bool Visible, bool Enabled);

/// <summary>One step binding of a generated script, on the register body and the detail route.</summary>
/// <param name="No">The 1-based case step number.</param>
/// <param name="BindingState">One of <c>bound</c>, <c>unbound</c>, <c>not_applicable</c>.</param>
/// <param name="Reason">The closed unbound or not-applicable reason; absent for a bound step.</param>
/// <param name="Source">One of <c>rules</c>, <c>none</c>.</param>
/// <param name="Locator">The locator of a bound step.</param>
/// <param name="PreActionCheck">The check of a bound step.</param>
public sealed record ScriptStepBindingDto(
    int No,
    string BindingState,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason,
    string Source,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScriptLocatorDto? Locator,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScriptPreActionCheckDto? PreActionCheck);

/// <summary>The answer of <c>POST /v1/projects/{p}/generated-scripts</c>: the stored row's identity and state.</summary>
/// <param name="ScriptId">The derived script id.</param>
/// <param name="State">The stored state.</param>
/// <param name="LintState">The stored lint state (always <c>unavailable</c> until server lint exists).</param>
/// <param name="ContentHash">The verified content hash.</param>
/// <param name="Version">The row version.</param>
public sealed record RegisterGeneratedScriptResponse(
    Guid ScriptId,
    string State,
    string LintState,
    string ContentHash,
    int Version);

/// <summary>The case a generated script row names: id, code and pinned version.</summary>
/// <param name="Id">The manual test case.</param>
/// <param name="Code">Its immutable code.</param>
/// <param name="VersionNo">The case version the script was generated from.</param>
public sealed record GeneratedScriptCaseRefDto(Guid Id, string Code, int VersionNo);

/// <summary>One row of <c>GET /v1/projects/{p}/generated-scripts</c>. Carries no content, step text or locator.</summary>
/// <param name="ScriptId">The script id.</param>
/// <param name="ManualCase">The case it was generated from.</param>
/// <param name="EnvironmentKey">The environment key.</param>
/// <param name="State">One of <c>draft</c>, <c>active</c>, <c>flaky</c>, <c>retired</c>.</param>
/// <param name="BoundCount">Bound steps.</param>
/// <param name="UnboundCount">Unbound steps.</param>
/// <param name="NotApplicableCount">Not-applicable steps.</param>
/// <param name="LintState">One of <c>passed</c>, <c>failed</c>, <c>unavailable</c>.</param>
/// <param name="CreatedAt">When the row was stored.</param>
/// <param name="RevisionState">One of <c>none</c> or <c>approved</c>.</param>
/// <param name="Stability">What the newest counted runs show; apart from the approval and from the stored state.</param>
public sealed record GeneratedScriptListItemDto(
    Guid ScriptId,
    GeneratedScriptCaseRefDto ManualCase,
    string EnvironmentKey,
    string State,
    int BoundCount,
    int UnboundCount,
    int NotApplicableCount,
    string LintState,
    DateTimeOffset CreatedAt,
    string RevisionState,
    ScriptStabilitySummaryDto Stability);

/// <summary>One keyset page of generated scripts, newest first.</summary>
/// <param name="Items">The rows of this page.</param>
/// <param name="NextCursor">The opaque cursor of the next page, or null on the last page.</param>
public sealed record GeneratedScriptListResponse(
    IReadOnlyList<GeneratedScriptListItemDto> Items,
    string? NextCursor);

/// <summary>One generated script with its step bindings; the script content itself is never returned.</summary>
/// <param name="ScriptId">The script id.</param>
/// <param name="ManualCase">The case it was generated from.</param>
/// <param name="TestCaseId">The linked catalog case, or null.</param>
/// <param name="EnvironmentKey">The environment key.</param>
/// <param name="State">One of <c>draft</c>, <c>active</c>, <c>flaky</c>, <c>retired</c>.</param>
/// <param name="Version">The row version (the ETag).</param>
/// <param name="ContentHash">The content hash.</param>
/// <param name="LintState">One of <c>passed</c>, <c>failed</c>, <c>unavailable</c>.</param>
/// <param name="Steps">The step bindings in step order.</param>
/// <param name="CreatedAt">When the row was stored.</param>
/// <param name="Revision">The script's approved revision, or <c>none</c>.</param>
/// <param name="Stability">The signal and the newest run evidence; apart from the approval.</param>
/// <param name="ActivatedAt">When the script first became active, or absent.</param>
/// <param name="RetiredAt">When the script was retired, or absent.</param>
/// <param name="RetireReason">The closed retire reason, or absent.</param>
public sealed record GeneratedScriptDetailDto(
    Guid ScriptId,
    GeneratedScriptCaseRefDto ManualCase,
    Guid? TestCaseId,
    string EnvironmentKey,
    string State,
    int Version,
    string ContentHash,
    string LintState,
    IReadOnlyList<ScriptStepBindingDto> Steps,
    DateTimeOffset CreatedAt,
    ScriptRevisionSummaryDto Revision,
    ScriptStabilityDto Stability,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ActivatedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? RetiredAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RetireReason);

/// <summary>The body of <c>POST /v1/projects/{p}/generated-scripts/context</c>: the approved case and environment key.</summary>
/// <param name="ManualTestCaseId">The approved manual test case.</param>
/// <param name="EnvironmentKey">The environment key; no URL is accepted from the caller.</param>
public sealed record ScriptGenerationContextRequest(Guid ManualTestCaseId, string EnvironmentKey);

/// <summary>The wire shape of <c>POST /v1/projects/{p}/generated-scripts</c>, judged against <c>generated-script.v1</c>.</summary>
/// <param name="ManualTestCaseId">The manual test case the script was generated from.</param>
/// <param name="ManualTestCaseVersionNo">The approved case version.</param>
/// <param name="EnvironmentKey">The environment key.</param>
/// <param name="EnvironmentRevisionHash">The environment revision hash the script was generated against.</param>
/// <param name="Content">The whole script text, first line included.</param>
/// <param name="ContentHash">The declared <c>sha256:</c> content hash.</param>
/// <param name="LintState">The client's lint verdict; ignored and stored <c>unavailable</c>.</param>
/// <param name="Steps">The step bindings.</param>
public sealed record RegisterGeneratedScriptRequest(
    Guid ManualTestCaseId,
    int ManualTestCaseVersionNo,
    string EnvironmentKey,
    string EnvironmentRevisionHash,
    string Content,
    string ContentHash,
    string? LintState,
    IReadOnlyList<ScriptStepBindingDto> Steps);

/// <summary>The build a run tested: the four values that must all be equal for two runs to count as one build.</summary>
/// <param name="TestCommit">The commit the run declared.</param>
/// <param name="EnvironmentRevisionId">The environment revision of the run.</param>
/// <param name="ComponentsHash">The <c>sha256:</c> hash of the canonical component map.</param>
/// <param name="CaseRevisionId">The case revision the run planned.</param>
public sealed record ScriptBuildDto(string TestCommit, Guid EnvironmentRevisionId, string ComponentsHash, Guid CaseRevisionId);

/// <summary>The stability of one script on a list row.</summary>
/// <param name="Signal">One of <c>stable</c>, <c>unstable</c>, <c>insufficient</c>, <c>no_evidence</c>.</param>
/// <param name="Build">The build of the newest counted run; absent without evidence.</param>
public sealed record ScriptStabilitySummaryDto(
    string Signal,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScriptBuildDto? Build);

/// <summary>What one finished run showed about one script.</summary>
/// <param name="RunId">The run.</param>
/// <param name="Outcome">One of <c>green</c>, <c>retry_green</c>, <c>red</c>, <c>excluded</c>.</param>
/// <param name="Reason">The closed reason of an <c>excluded</c> run; absent otherwise.</param>
/// <param name="RunOrigin">The caller-declared origin of the run; never verified.</param>
/// <param name="ScriptRevisionHash">The revision hash the run pinned.</param>
/// <param name="TestCommit">The commit the run declared, or absent.</param>
/// <param name="EnvironmentRevisionId">The environment revision, or absent.</param>
/// <param name="AttemptNo">The highest attempt number, or absent.</param>
/// <param name="FinishedAt">When the run finished.</param>
public sealed record ScriptRunEvidenceDto(
    Guid RunId,
    string Outcome,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason,
    string RunOrigin,
    string ScriptRevisionHash,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TestCommit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? EnvironmentRevisionId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AttemptNo,
    DateTimeOffset FinishedAt);

/// <summary>The stability of one script on its detail read.</summary>
/// <param name="Signal">One of <c>stable</c>, <c>unstable</c>, <c>insufficient</c>, <c>no_evidence</c>.</param>
/// <param name="Runs">At most 20 runs, newest first, excluded ones included.</param>
public sealed record ScriptStabilityDto(string Signal, IReadOnlyList<ScriptRunEvidenceDto> Runs);

/// <summary>The answer of <c>POST /v1/projects/{p}/generated-scripts/{s}/stability-check</c>.</summary>
/// <param name="State">The state after the check.</param>
/// <param name="Changed">The check moved the state.</param>
/// <param name="Signal">The signal after the check.</param>
/// <param name="Runs">At most 20 runs, newest first.</param>
public sealed record ScriptStabilityCheckResponse(string State, bool Changed, string Signal, IReadOnlyList<ScriptRunEvidenceDto> Runs);

/// <summary>The answer of the activate and retire routes.</summary>
/// <param name="State">The state after the call.</param>
/// <param name="Changed">The call moved the state.</param>
public sealed record ScriptStateResponse(string State, bool Changed);

/// <summary>The body of <c>POST /v1/projects/{p}/generated-scripts/{s}/retire</c>.</summary>
/// <param name="Reason">One of <c>superseded</c>, <c>obsolete_case</c>, <c>replaced_by_new_generation</c>, <c>withdrawn</c>.</param>
public sealed record RetireGeneratedScriptRequest(string Reason);
