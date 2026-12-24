using System.Text.Json;

namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>
/// The body of <c>POST /v1/projects/{p}/manual-runs</c>: a documented shape of the request. The route reads the raw
/// body, so one bad member is answered with its own 422 path.
/// </summary>
/// <param name="Name">1..200 code points.</param>
/// <param name="BuildLabel">1..128 code points naming the build under test.</param>
/// <param name="Selection">Which cases to run: exactly one member of it.</param>
/// <param name="EnvironmentRevisionId">Optional environment revision of this project.</param>
/// <param name="ReleaseId">Optional active release of this project.</param>
public sealed record CreateManualRunRequest(
    string Name,
    string BuildLabel,
    ManualRunSelectionRequest Selection,
    Guid? EnvironmentRevisionId = null,
    Guid? ReleaseId = null);

/// <summary>Exactly one of the three members.</summary>
/// <param name="FeatureNodeId">Every case under this node and its subtree.</param>
/// <param name="RequirementIds">1..50 requirements; the cases linked to them.</param>
/// <param name="CaseIds">The cases themselves.</param>
public sealed record ManualRunSelectionRequest(
    Guid? FeatureNodeId = null,
    IReadOnlyList<Guid>? RequirementIds = null,
    IReadOnlyList<Guid>? CaseIds = null);

/// <summary>One case pinned by a run.</summary>
/// <param name="RunCaseId">The id a result names.</param>
/// <param name="ManualTestCaseId">The case.</param>
/// <param name="AuthoringVersionId">The version of the case the run pinned.</param>
/// <param name="Position">1-based order within the run.</param>
public sealed record ManualRunPinnedCaseDto(
    Guid RunCaseId,
    Guid ManualTestCaseId,
    Guid AuthoringVersionId,
    int Position);

/// <summary>Selected cases that were not taken, counted per reason.</summary>
/// <param name="Retired">Retired cases.</param>
/// <param name="NotApproved">Cases that are still drafts.</param>
public sealed record ManualRunExcludedDto(int Retired, int NotApproved);

/// <summary>The 201 answer of a create.</summary>
/// <param name="RunId">The run.</param>
/// <param name="State">Always <c>open</c>.</param>
/// <param name="Cases">The pinned cases in run order.</param>
/// <param name="Excluded">What the selection held but the run did not take.</param>
public sealed record ManualRunCreatedDto(
    Guid RunId,
    string State,
    IReadOnlyList<ManualRunPinnedCaseDto> Cases,
    ManualRunExcludedDto Excluded);

/// <summary>One row of the run list.</summary>
/// <param name="RunId">The run.</param>
/// <param name="Name">Its name.</param>
/// <param name="BuildLabel">The build under test.</param>
/// <param name="State"><c>open</c> or <c>closed</c>.</param>
/// <param name="EnvironmentRevisionId">The environment revision, when one was named.</param>
/// <param name="ReleaseId">The bound release, when there is one.</param>
/// <param name="CaseCount">How many cases the run pinned.</param>
/// <param name="Counts">Cases per latest result in this run, open or closed.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="ClosedAt">When it was closed, or null while open.</param>
public sealed record ManualRunSummaryDto(
    Guid RunId,
    string Name,
    string BuildLabel,
    string State,
    Guid? EnvironmentRevisionId,
    Guid? ReleaseId,
    int CaseCount,
    ManualOutcomeCountsDto Counts,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ClosedAt);

/// <summary>A keyset page of a project's runs, newest first.</summary>
/// <param name="Items">The page.</param>
/// <param name="NextCursor">The opaque cursor of the next page, or null on the last one.</param>
public sealed record ManualRunListResponse(IReadOnlyList<ManualRunSummaryDto> Items, string? NextCursor);

/// <summary>One file attached to a manual result: what a reader may see, never a link or an object key.</summary>
/// <param name="ArtifactId">The artifact; its bytes are fetched through the artifact download route.</param>
/// <param name="Kind"><c>screenshot</c>, <c>video</c> or <c>trace</c>.</param>
/// <param name="Bytes">The verified size, or null while the upload is not complete.</param>
/// <param name="State">The artifact lifecycle state.</param>
/// <param name="ScanState">The secret-scan state, or null while the upload is not complete.</param>
/// <param name="FileName">The uploader's file name, when one was given; user text.</param>
public sealed record ManualResultFileDto(
    Guid ArtifactId,
    string Kind,
    long? Bytes,
    string State,
    string? ScanState,
    string? FileName);

/// <summary>One stored result.</summary>
/// <param name="ResultId">The result.</param>
/// <param name="RunCaseId">The pinned case it is for.</param>
/// <param name="Status"><c>passed</c>, <c>failed</c>, <c>blocked</c> or <c>skipped</c>.</param>
/// <param name="Note">The tester's note, when there is one.</param>
/// <param name="ExecutedBy">The membership that recorded it.</param>
/// <param name="ExecutedAt">When it was recorded.</param>
/// <param name="Sequence">The append order within the case; the latest result has the highest.</param>
/// <param name="Files">The files attached to it, ordered by artifact id; empty when there are none.</param>
public sealed record ManualResultDto(
    Guid ResultId,
    Guid RunCaseId,
    string Status,
    string? Note,
    Guid ExecutedBy,
    DateTimeOffset ExecutedAt,
    int Sequence,
    IReadOnlyList<ManualResultFileDto> Files);

/// <summary>One pinned case with its pinned text and its latest result.</summary>
/// <param name="RunCaseId">The id a result names.</param>
/// <param name="ManualTestCaseId">The case.</param>
/// <param name="AuthoringVersionId">The pinned version.</param>
/// <param name="VersionNo">The pinned version's number.</param>
/// <param name="Position">1-based order within the run.</param>
/// <param name="Content">The case exactly as that version stored it.</param>
/// <param name="LatestResult">Null while nothing was recorded.</param>
public sealed record ManualRunCaseDto(
    Guid RunCaseId,
    Guid ManualTestCaseId,
    Guid AuthoringVersionId,
    int VersionNo,
    int Position,
    JsonElement Content,
    ManualResultDto? LatestResult);

/// <summary>One run with a page of its cases.</summary>
/// <param name="RunId">The run.</param>
/// <param name="ProjectId">Its project.</param>
/// <param name="Name">Its name.</param>
/// <param name="BuildLabel">The build under test.</param>
/// <param name="State"><c>open</c> or <c>closed</c>.</param>
/// <param name="EnvironmentRevisionId">The environment revision, when one was named.</param>
/// <param name="ReleaseId">The bound release, when there is one.</param>
/// <param name="CaseCount">How many cases the run pinned.</param>
/// <param name="Counts">Cases per latest result in this run, open or closed.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="ClosedAt">When it was closed, or null while open.</param>
/// <param name="ManualEvidenceRevisionId">The frozen evidence revision of a closed run, or null while open.</param>
/// <param name="ContentHash">The revision's content hash, or null while open.</param>
/// <param name="Cases">The page, in run order.</param>
/// <param name="NextCursor">The opaque cursor of the next page, or null on the last one.</param>
public sealed record ManualRunDetailDto(
    Guid RunId,
    Guid ProjectId,
    string Name,
    string BuildLabel,
    string State,
    Guid? EnvironmentRevisionId,
    Guid? ReleaseId,
    int CaseCount,
    ManualOutcomeCountsDto Counts,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ClosedAt,
    Guid? ManualEvidenceRevisionId,
    string? ContentHash,
    IReadOnlyList<ManualRunCaseDto> Cases,
    string? NextCursor);

/// <summary>The body of <c>POST /v1/manual-runs/{r}/results</c>.</summary>
/// <param name="RunCaseId">The pinned case.</param>
/// <param name="Status"><c>passed</c>, <c>failed</c>, <c>blocked</c> or <c>skipped</c>.</param>
/// <param name="Note">Optional, at most 4000 code points.</param>
/// <param name="ArtifactIds">Optional, at most 10 distinct complete files uploaded to this run case.</param>
public sealed record RecordManualResultRequest(
    Guid RunCaseId,
    string Status,
    string? Note = null,
    IReadOnlyList<Guid>? ArtifactIds = null);

/// <summary>The body of <c>POST /v1/manual-runs/{r}/release</c>.</summary>
/// <param name="ReleaseId">An active release of the run's project.</param>
public sealed record BindManualRunReleaseRequest(Guid ReleaseId);

/// <summary>The 200 answer of a bind.</summary>
/// <param name="RunId">The run.</param>
/// <param name="ReleaseId">The release it is now bound to.</param>
public sealed record ManualRunReleaseDto(Guid RunId, Guid ReleaseId);

/// <summary>The 200 answer of a close: the frozen evidence revision and what it holds.</summary>
/// <param name="RunId">The run that was closed.</param>
/// <param name="ManualEvidenceRevisionId">The immutable revision that froze the run.</param>
/// <param name="ReleaseId">The release the run was bound to when it closed; null for an unbound run.</param>
/// <param name="ContentHash"><c>sha256:&lt;hex&gt;</c> over the run, release, component-set hash and results.</param>
/// <param name="CaseCount">How many pinned cases the revision holds.</param>
/// <param name="WithoutResultCount">How many of them had no result when the run closed.</param>
public sealed record ManualRunCloseDto(
    Guid RunId,
    Guid ManualEvidenceRevisionId,
    Guid? ReleaseId,
    string ContentHash,
    int CaseCount,
    int WithoutResultCount);
