namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>One block of the description: a heading and its lines, plain text.</summary>
/// <param name="Heading">A fixed heading.</param>
/// <param name="Lines">The redacted lines under it; never empty.</param>
internal sealed record TrackerTextBlock(string Heading, IReadOnlyList<string> Lines)
{
    /// <summary>The type name only.</summary>
    public override string ToString() => nameof(TrackerTextBlock);
}

/// <summary>One create call.</summary>
/// <param name="OperationId">The filing; its marker travels with the issue.</param>
/// <param name="ClientIssueId">The id the client chooses where the provider allows it (Linear).</param>
/// <param name="Target">The site and project, or the team.</param>
/// <param name="Draft">The previewed bytes.</param>
internal sealed record TrackerIssueRequest(
    Guid OperationId, Guid ClientIssueId, TrackerIssueTarget Target, TrackerIssueDraft Draft);

/// <summary>What one create call ended as. Anything not provably refused is unknown.</summary>
internal abstract record TrackerCreateAnswer
{
    internal sealed record Created(TrackerIssueRef Issue) : TrackerCreateAnswer;

    /// <summary>The provider refused and filed nothing.</summary>
    /// <param name="Unauthorized">True when the access token itself was refused.</param>
    internal sealed record Refused(bool Unauthorized) : TrackerCreateAnswer;

    /// <summary>A lost answer, a timeout or an error that may follow a filed issue.</summary>
    internal sealed record Unknown : TrackerCreateAnswer;
}

/// <summary>Writes one provider's issues. No method retries, and no method throws for a provider failure.</summary>
internal interface ITrackerIssueWriter
{
    TrackerProvider Provider { get; }

    /// <summary>The description exactly as the provider receives it.</summary>
    string Describe(IReadOnlyList<TrackerTextBlock> blocks);

    /// <summary>Files the issue once. The caller's cancellation is not observed after the request left.</summary>
    Task<TrackerCreateAnswer> CreateAsync(string accessToken, TrackerIssueRequest request, CancellationToken cancellationToken);

    /// <summary>The issue carrying this filing's marker, or null when the provider shows none or did not answer.</summary>
    Task<TrackerIssueRef?> FindByMarkerAsync(
        string accessToken, TrackerIssueTarget target, Guid operationId, Guid clientIssueId, CancellationToken cancellationToken);

    /// <summary>Makes sure the saved issue links to the evidence; an existing link is left as it is. False when it could not.</summary>
    Task<bool> EnsureLinkAsync(
        string accessToken, TrackerIssueTarget target, string providerIssueId, Uri evidenceUrl, CancellationToken cancellationToken);
}
