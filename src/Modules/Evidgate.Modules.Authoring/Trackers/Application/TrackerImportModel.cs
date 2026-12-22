namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>What an imported issue is to Evidgate: a story or an epic becomes a requirement, a bug or anything else stays a tracker item.</summary>
internal enum TrackerItemKind { Story, Epic, Bug, Other }

/// <summary>One place a token can read: a Jira site (the cloud id) or a Linear team.</summary>
/// <param name="Id">The provider's stable handle (Jira cloud id, Linear team id).</param>
/// <param name="Name">Display name.</param>
internal sealed record TrackerResource(string Id, string Name);

/// <summary>
/// The caller's choice of what to read. Jira uses <see cref="Query"/> (JQL), <see cref="ProjectRef"/> (project key),
/// <see cref="EpicRef"/> (epic key) and <see cref="AcceptanceField"/> (a custom field id); Linear uses the team
/// <see cref="ResourceId"/>, <see cref="ProjectRef"/>, <see cref="CycleRef"/> and <see cref="BugLabel"/>.
/// </summary>
/// <param name="ResourceId">A resource the token was offered: validated against the provider before any issue is read.</param>
/// <param name="Query">Jira JQL, else null.</param>
/// <param name="ProjectRef">Jira project key or Linear project id.</param>
/// <param name="EpicRef">Jira epic key whose children are read.</param>
/// <param name="CycleRef">Linear cycle id.</param>
/// <param name="BugLabel">Linear bug label; null means a case-insensitive "Bug".</param>
/// <param name="AcceptanceField">Jira custom field id holding the acceptance criteria; null means the description section.</param>
internal sealed record TrackerImportFilter(
    string ResourceId,
    string? Query,
    string? ProjectRef,
    string? EpicRef,
    string? CycleRef,
    string? BugLabel,
    string? AcceptanceField);

/// <summary>
/// One upstream issue as the sources normalise it. Text is plain, NFC, at most 20 000 code points, with no HTML and no
/// fetched content; <see cref="Url"/> is display only.
/// </summary>
/// <param name="ProviderId">The provider's stable issue id (never the mutable key).</param>
/// <param name="Key">The display key or identifier (Jira key, Linear identifier); becomes the requirement external ref.</param>
/// <param name="Kind">The mapped kind.</param>
/// <param name="Title">Title, 1..200 code points.</param>
/// <param name="Body">Description without the acceptance-criteria section.</param>
/// <param name="Url">An https browse link on the provider's host, or null.</param>
/// <param name="ParentProviderId">The provider id of the epic (or parent issue), or null.</param>
/// <param name="AcceptanceCriteria">One entry per acceptance criterion, in order; empty for a bug or other item.</param>
/// <param name="IsOpen">Whether the provider reported the issue open; null when the response carried no usable status.</param>
internal sealed record ImportedIssue(
    string ProviderId,
    string Key,
    TrackerItemKind Kind,
    string Title,
    string Body,
    string? Url,
    string? ParentProviderId,
    IReadOnlyList<string> AcceptanceCriteria,
    bool? IsOpen = null);

/// <summary>The outcome of reading one page.</summary>
internal abstract record ImportPageResult
{
    /// <summary>A page of issues; <paramref name="NextCursor"/> is null on the last page; <paramref name="Skipped"/> counts issues the source dropped.</summary>
    internal sealed record Page(IReadOnlyList<ImportedIssue> Issues, string? NextCursor, int Skipped = 0) : ImportPageResult;

    /// <summary>The provider answered 429; the caller waits and asks for the same cursor again.</summary>
    internal sealed record Throttled(TimeSpan RetryAfter) : ImportPageResult;

    /// <summary>A safe, bounded category (unauthorized, unavailable, invalid_response, resource_not_offered); never a body or token.</summary>
    internal sealed record Failed(string Category) : ImportPageResult;
}

/// <summary>
/// The read side of one provider. Both calls are reads: nothing here can write to a tracker. The access token is held in
/// memory for the call and is never logged.
/// </summary>
internal interface ITrackerImportSource
{
    /// <summary>The provider this source reads.</summary>
    TrackerProvider Provider { get; }

    /// <summary>The resources the token may read; null on a refusal, an outage or an unusable answer.</summary>
    /// <param name="accessToken">The decrypted access token.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IReadOnlyList<TrackerResource>?> ListResourcesAsync(string accessToken, CancellationToken cancellationToken);

    /// <summary>
    /// Reads one page for <paramref name="filter"/>. The source refuses a <see cref="TrackerImportFilter.ResourceId"/> the
    /// token was not offered (<see cref="ImportPageResult.Failed"/> with <c>resource_not_offered</c>) before it reads an issue.
    /// </summary>
    /// <param name="accessToken">The decrypted access token.</param>
    /// <param name="filter">The caller's choice.</param>
    /// <param name="cursor">The provider cursor of the page, or null for the first.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<ImportPageResult> FetchPageAsync(string accessToken, TrackerImportFilter filter, string? cursor, CancellationToken cancellationToken);
}
