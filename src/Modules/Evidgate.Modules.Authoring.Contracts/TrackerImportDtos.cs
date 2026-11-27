namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>A selectable Jira site or Linear team.</summary>
/// <param name="Id">Provider resource id.</param>
/// <param name="Name">Display name.</param>
public sealed record TrackerResourceDto(string Id, string Name);

/// <summary>The resources the stored credential may read.</summary>
/// <param name="Resources">Available resources.</param>
public sealed record TrackerResourceResponse(IReadOnlyList<TrackerResourceDto> Resources);

/// <summary>Read-only tracker selection; provider query text is sent as data, never executed locally.</summary>
/// <param name="ResourceId">Offered site or team.</param>
/// <param name="Query">Jira query.</param>
/// <param name="ProjectRef">Provider project.</param>
/// <param name="EpicRef">Jira epic.</param>
/// <param name="CycleRef">Linear cycle.</param>
/// <param name="BugLabel">Linear bug label.</param>
/// <param name="AcceptanceField">Jira acceptance custom field.</param>
/// <param name="Cursor">Opaque provider cursor.</param>
public sealed record TrackerImportRequestDto(string ResourceId, string? Query = null, string? ProjectRef = null,
    string? EpicRef = null, string? CycleRef = null, string? BugLabel = null, string? AcceptanceField = null, string? Cursor = null);

/// <summary>A bounded preview of one mapped issue.</summary>
/// <param name="Key">Provider key.</param>
/// <param name="Kind">Mapped issue kind.</param>
/// <param name="Title">Normalized title.</param>
/// <param name="BodyExcerpt">At most 300 code points.</param>
/// <param name="AcceptanceCriteriaCount">Mapped criteria.</param>
/// <param name="Becomes">Requirement or tracker item.</param>
public sealed record TrackerImportPreviewItem(string Key, string Kind, string Title, string BodyExcerpt,
    int AcceptanceCriteriaCount, string Becomes);

/// <summary>A page preview; nothing is persisted.</summary>
/// <param name="Items">Mapped issues.</param>
/// <param name="NextCursor">Next provider page.</param>
public sealed record TrackerImportPreviewResponse(IReadOnlyList<TrackerImportPreviewItem> Items, string? NextCursor);

/// <summary>Import counts and resumable scan state. Partial scans never infer upstream removals.</summary>
/// <param name="IssuesRead">Issues consumed.</param>
/// <param name="RequirementsCreated">New requirements including criteria.</param>
/// <param name="RequirementsUpdated">Updated requirements.</param>
/// <param name="IssuesUnchanged">Unchanged issues.</param>
/// <param name="TrackerItems">Issues stored only as tracker items.</param>
/// <param name="Skipped">Unusable issue identities.</param>
/// <param name="ParentsUnresolved">Children awaiting an unimported parent.</param>
/// <param name="Partial">Whether the scan stopped before its end.</param>
/// <param name="NextCursor">Cursor to resume idempotently.</param>
/// <param name="StopReason">Safe stop category.</param>
public sealed record TrackerImportResponse(int IssuesRead, int RequirementsCreated, int RequirementsUpdated,
    int IssuesUnchanged, int TrackerItems, int Skipped, int ParentsUnresolved, bool Partial, string? NextCursor, string? StopReason);
