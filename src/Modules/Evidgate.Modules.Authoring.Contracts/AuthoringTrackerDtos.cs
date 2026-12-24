namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>
/// The answer of <c>POST /v1/projects/{p}/tracker-connections/{provider}/authorize</c>: where to send the browser. The
/// URL carries the single-use state; it is never stored in clear and never logged.
/// </summary>
/// <param name="AuthorizationUrl">The provider's consent page, always on its fixed host.</param>
/// <param name="ExpiresAt">When the consent expires unused.</param>
public sealed record TrackerAuthorizeResponse(string AuthorizationUrl, DateTimeOffset ExpiresAt);

/// <summary>What a connection can do. Read-only until a write consent adds issue creation.</summary>
/// <param name="CreateIssue">Whether the connection holds write consent and may file issues.</param>
public sealed record TrackerCapabilitiesDto(bool CreateIssue);

/// <summary>One tracker connection as the status routes report it. No token, cipher or provider id is ever returned.</summary>
/// <param name="Id">The connection, which disconnect addresses.</param>
/// <param name="Provider">One of <c>jira_cloud</c>, <c>linear</c>.</param>
/// <param name="State">One of <c>active</c>, <c>needs_reauth</c>, <c>disconnected</c>.</param>
/// <param name="Capabilities">What the connection may do.</param>
/// <param name="GrantedScopes">The scopes the provider granted.</param>
/// <param name="CreatedAt">When the connection was made.</param>
public sealed record TrackerConnectionDto(
    Guid Id,
    string Provider,
    string State,
    TrackerCapabilitiesDto Capabilities,
    IReadOnlyList<string> GrantedScopes,
    DateTimeOffset CreatedAt);

/// <summary>The answer of <c>GET /v1/projects/{p}/tracker-connections</c>: every connection of the project, newest last.</summary>
/// <param name="Items">The connections.</param>
public sealed record TrackerConnectionListResponse(IReadOnlyList<TrackerConnectionDto> Items);

/// <summary>What the last finished runs of a connection's sync counted; every member is zero before the first run.</summary>
/// <param name="Read">Issues read from the tracker.</param>
/// <param name="Created">Requirements created.</param>
/// <param name="Updated">Requirements that got a new version.</param>
/// <param name="Unchanged">Issues whose requirement was already current.</param>
/// <param name="ItemsOnly">Issues kept only as tracker items (bugs and other types).</param>
/// <param name="Skipped">Issues the run could not take.</param>
/// <param name="Removed">Items marked as no longer in the selection.</param>
public sealed record TrackerSyncCountsDto(int Read, int Created, int Updated, int Unchanged, int ItemsOnly, int Skipped, int Removed);

/// <summary>
/// The sync of one connection, as <c>POST</c> and <c>GET /v1/projects/{p}/tracker-connections/{c}/sync</c> answer it. It
/// carries no token, no state, no verifier, no selection text and no issue text.
/// </summary>
/// <param name="State">One of <c>idle</c>, <c>queued</c>, <c>running</c>; a run whose lease has run out reads <c>idle</c>.</param>
/// <param name="Trigger">One of <c>manual</c>, <c>scheduled</c> while a run is queued or running, else null.</param>
/// <param name="NextSyncAt">When the daily schedule queues the next run, or null when the connection was never synced.</param>
/// <param name="LastFinishedAt">When the last run ended, whatever its outcome.</param>
/// <param name="LastCompletedAt">When the last run that read the whole selection ended.</param>
/// <param name="LastOutcome">One of <c>completed</c>, <c>partial</c>, <c>failed</c>.</param>
/// <param name="LastReason">A fixed category that says why a run was not clean, or null.</param>
/// <param name="LastCounts">What the last run counted.</param>
public sealed record TrackerSyncStatusDto(
    string State,
    string? Trigger,
    DateTimeOffset? NextSyncAt,
    DateTimeOffset? LastFinishedAt,
    DateTimeOffset? LastCompletedAt,
    string? LastOutcome,
    string? LastReason,
    TrackerSyncCountsDto LastCounts);

/// <summary>One stored bug item; the title is untrusted tracker text and the url is already display-filtered.</summary>
/// <param name="TrackerItemId">The stored item.</param>
/// <param name="Provider">One of <c>jira_cloud</c>, <c>linear</c>.</param>
/// <param name="Key">The provider key or identifier.</param>
/// <param name="Title">The stored title, or null.</param>
/// <param name="Url">An https link on the provider's own host, or null.</param>
/// <param name="IsOpen">Whether the last sync read the item as open; null until a status was read.</param>
public sealed record TrackerBugDto(
    Guid TrackerItemId,
    string Provider,
    string Key,
    string? Title,
    string? Url,
    bool? IsOpen);

/// <summary>One keyset page of a project's live bug items (<c>GET .../tracker-bugs</c>).</summary>
/// <param name="Items">The items of this page.</param>
/// <param name="NextCursor">The cursor of the next page, or null on the last page.</param>
public sealed record TrackerBugListResponse(IReadOnlyList<TrackerBugDto> Items, string? NextCursor);

/// <summary>One link of an open bug to a test case.</summary>
/// <param name="LinkId">The link row.</param>
/// <param name="Bug">The bug item.</param>
public sealed record TrackerItemLinkDto(Guid LinkId, TrackerBugDto Bug);

/// <summary>The open bugs linked to one case (<c>GET .../tracker-item-links</c>).</summary>
/// <param name="Items">At most 200 links.</param>
/// <param name="HasMore">Whether more links exist.</param>
public sealed record TrackerItemLinkListResponse(IReadOnlyList<TrackerItemLinkDto> Items, bool HasMore);

/// <summary>The body of <c>POST .../tracker-item-links</c>: one bug and exactly one target case.</summary>
/// <param name="TrackerItemId">The bug item.</param>
/// <param name="ManualTestCaseId">The manual test case, when this is the target.</param>
/// <param name="TestCaseId">The catalog test case, when this is the target.</param>
public sealed record CreateTrackerItemLinkRequest(Guid TrackerItemId, Guid? ManualTestCaseId, Guid? TestCaseId);

/// <summary>The answer of <c>POST .../tracker-item-links</c>.</summary>
/// <param name="LinkId">The created link row.</param>
public sealed record CreateTrackerItemLinkResponse(Guid LinkId);

/// <summary>The failed result an issue is filed from: <c>manual_result_id</c>, or the three members of one attempt.</summary>
/// <param name="ManualResultId">One manual result.</param>
/// <param name="RunId">The automated run.</param>
/// <param name="ExecutionKey">The execution inside the run.</param>
/// <param name="AttemptNo">The attempt number.</param>
public sealed record TrackerIssueSourceDto(Guid? ManualResultId, Guid? RunId, string? ExecutionKey, int? AttemptNo);

/// <summary>The body of <c>POST /v1/projects/{p}/tracker/issues/preview</c>.</summary>
/// <param name="ConnectionId">The connection to file into.</param>
/// <param name="Source">The failed result.</param>
public sealed record TrackerIssuePreviewRequest(Guid ConnectionId, TrackerIssueSourceDto Source);

/// <summary>The body of <c>POST /v1/projects/{p}/tracker/issues</c>.</summary>
/// <param name="ConnectionId">The connection to file into.</param>
/// <param name="Source">The failed result.</param>
/// <param name="ContentHash">The hash the preview answered.</param>
public sealed record TrackerIssueCreateRequest(Guid ConnectionId, TrackerIssueSourceDto Source, string ContentHash);

/// <summary>Exactly what a filing would send to the tracker.</summary>
/// <param name="Provider">One of <c>jira_cloud</c>, <c>linear</c>.</param>
/// <param name="Title">The issue title.</param>
/// <param name="Description">The description as the provider receives it: ADF JSON for Jira, Markdown for Linear.</param>
/// <param name="EvidenceUrl">The Evidgate link attached to the issue.</param>
/// <param name="ContentHash">Names these bytes on the create call.</param>
public sealed record TrackerIssuePreviewDto(
    string Provider, string Title, string Description, string EvidenceUrl, string ContentHash);

/// <summary>One filing.</summary>
/// <param name="Id">The filing.</param>
/// <param name="ConnectionId">The connection it files into.</param>
/// <param name="State">One of <c>reserved</c>, <c>created</c>, <c>linked</c>, <c>link_failed</c>, <c>unknown</c>, <c>refused</c>.</param>
/// <param name="RefusalReason">Why a refused filing sent or created nothing; null otherwise.</param>
/// <param name="IssueKey">The tracker's issue key once it is known.</param>
/// <param name="TrackerItemId">The stored bug item once the issue is known.</param>
/// <param name="ReservedAt">When the filing was reserved.</param>
public sealed record TrackerIssueOperationDto(
    Guid Id,
    Guid ConnectionId,
    string State,
    string? RefusalReason,
    string? IssueKey,
    Guid? TrackerItemId,
    DateTimeOffset ReservedAt);

/// <summary>What creating an issue answers: the filing, and whether it existed before this request reserved one.</summary>
/// <param name="Id">The filing.</param>
/// <param name="ConnectionId">The connection it files into.</param>
/// <param name="State">One of <c>reserved</c>, <c>created</c>, <c>linked</c>, <c>link_failed</c>, <c>unknown</c>, <c>refused</c>.</param>
/// <param name="RefusalReason">Why a refused filing sent or created nothing; null otherwise.</param>
/// <param name="IssueKey">The tracker's issue key once it is known.</param>
/// <param name="TrackerItemId">The stored bug item once the issue is known.</param>
/// <param name="ReservedAt">When the filing was reserved.</param>
/// <param name="AlreadyFiled">
/// True when the filing for this connection and source already existed before this request: the request only continued
/// it. False for the request that reserved it.
/// </param>
public sealed record TrackerIssueCreateResponse(
    Guid Id,
    Guid ConnectionId,
    string State,
    string? RefusalReason,
    string? IssueKey,
    Guid? TrackerItemId,
    DateTimeOffset ReservedAt,
    bool AlreadyFiled);
