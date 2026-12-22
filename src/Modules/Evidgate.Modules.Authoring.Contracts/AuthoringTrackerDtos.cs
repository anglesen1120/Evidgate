namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>
/// The answer of <c>POST /v1/projects/{p}/tracker-connections/{provider}/authorize</c>: where to send the browser. The
/// URL carries the single-use state; it is never stored in clear and never logged.
/// </summary>
/// <param name="AuthorizationUrl">The provider's consent page, always on its fixed host.</param>
/// <param name="ExpiresAt">When the consent expires unused.</param>
public sealed record TrackerAuthorizeResponse(string AuthorizationUrl, DateTimeOffset ExpiresAt);

/// <summary>What a connection can do. Read-only until a later consent adds write access.</summary>
/// <param name="CreateIssue">Always false: no connection holds write consent.</param>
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
