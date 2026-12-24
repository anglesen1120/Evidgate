namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>What an issue is filed from: one manual result, or one automated attempt. Never both.</summary>
/// <param name="ManualResultId">The manual result; empty for an attempt.</param>
/// <param name="RunId">The automated run; empty for a manual result.</param>
/// <param name="ExecutionKey">The execution inside the run; null for a manual result.</param>
/// <param name="AttemptNo">The attempt number; zero for a manual result.</param>
internal readonly record struct TrackerIssueSource(Guid ManualResultId, Guid RunId, string? ExecutionKey, int AttemptNo)
{
    internal bool IsManual => ExecutionKey is null;
}

/// <summary>One step as it may leave: the action and what was expected, never the step's data.</summary>
/// <param name="Action">What the tester does.</param>
/// <param name="Expected">What should happen, or null.</param>
internal sealed record TrackerStep(string Action, string? Expected);

/// <summary>Everything of a failed result that an issue may name, before redaction.</summary>
internal sealed record TrackerIssueFacts(
    string Title,
    IReadOnlyList<TrackerStep> Steps,
    string? Actual,
    string? Environment,
    string? Build,
    Uri EvidenceUrl,
    Guid? ManualTestCaseId,
    Guid? TestCaseId)
{
    /// <summary>The type name only: notes and failure messages are untrusted and must not reach a log.</summary>
    public override string ToString() => nameof(TrackerIssueFacts);
}

/// <summary>Where the provider files the issue: the Jira site and project key, or the Linear team.</summary>
/// <param name="ResourceId">The Jira cloud id or the Linear team id.</param>
/// <param name="ProjectKey">The Jira project key; null for Linear.</param>
internal sealed record TrackerIssueTarget(string ResourceId, string? ProjectKey);

/// <summary>Exactly what is sent, with the hash a create must name.</summary>
internal sealed record TrackerIssueDraft(string Title, string Description, Uri EvidenceUrl, string ContentHash)
{
    /// <summary>The type name only.</summary>
    public override string ToString() => nameof(TrackerIssueDraft);
}

/// <summary>An issue the provider holds.</summary>
/// <param name="ProviderId">The provider's immutable id.</param>
/// <param name="Key">The display key, such as <c>DEMO-12</c>.</param>
/// <param name="Title">The provider's title.</param>
/// <param name="Url">The https browse URL, or null when the provider did not answer one.</param>
internal sealed record TrackerIssueRef(string ProviderId, string Key, string Title, string? Url);

/// <summary>The stored state of one filing; the lowercase names are the database and wire values.</summary>
internal static class TrackerIssueStates
{
    internal const string Reserved = "reserved";
    internal const string Created = "created";
    internal const string Linked = "linked";
    internal const string LinkFailed = "link_failed";
    internal const string Unknown = "unknown";
    internal const string Refused = "refused";

    /// <summary>How long a reservation may stay open before it is read as unknown; far above the provider deadline.</summary>
    internal static readonly TimeSpan ReservationBound = TimeSpan.FromMinutes(2);
}

/// <summary>Why a filing was refused after its reservation; the source is free again.</summary>
internal static class TrackerIssueRefusals
{
    internal const string ProviderRefused = "provider_refused";
    internal const string WriteDisabled = "write_disabled";
    internal const string TokenUnavailable = "token_unavailable";
    internal const string PreviewChanged = "preview_changed";
    internal const string SourceNotFailed = "source_not_failed";
    internal const string RateLimited = "rate_limited";
}

/// <summary>One stored filing.</summary>
internal sealed record TrackerIssueOperation(
    Guid Id,
    Guid ProjectId,
    Guid ConnectionId,
    TrackerProvider Provider,
    TrackerIssueSource Source,
    Guid? ManualTestCaseId,
    Guid? TestCaseId,
    Guid ClientIssueId,
    TrackerIssueTarget Target,
    Guid RequestedByMembershipId,
    string ContentHash,
    Uri EvidenceUrl,
    string State,
    string? RefusalReason,
    DateTimeOffset ReservedAt,
    DateTimeOffset? DispatchedAt,
    string? ProviderIssueId,
    string? IssueKey,
    Guid? TrackerItemId)
{
    /// <summary>A reservation past its bound has lost its caller: nobody may assume nothing was sent.</summary>
    internal string StateAt(DateTimeOffset now) =>
        State == TrackerIssueStates.Reserved && now - ReservedAt > TrackerIssueStates.ReservationBound
            ? TrackerIssueStates.Unknown
            : State;
}
