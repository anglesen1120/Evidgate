namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>One manual result with what its case pinned, as stored.</summary>
internal sealed record TrackerManualSource(
    string Status,
    bool Superseded,
    string? Note,
    Guid ManualRunId,
    Guid ManualTestCaseId,
    string Content,
    string BuildLabel,
    Guid? ReleaseId,
    Guid? EnvironmentRevisionId)
{
    /// <summary>The type name only: the note is untrusted.</summary>
    public override string ToString() => nameof(TrackerManualSource);
}

/// <summary>A connection's stored choice of what to import, and the site or team a sync bound it to.</summary>
/// <param name="Selection">Null when nothing was ever selected.</param>
/// <param name="UpstreamResourceId">The bound provider tenant, or null.</param>
internal sealed record TrackerStoredTarget(TrackerSelection? Selection, string? UpstreamResourceId);

/// <summary>Whether a connection may still write, read under a row lock.</summary>
internal sealed record TrackerWriteState(TrackerConnectionState State, bool CreateIssueEnabled)
{
    internal bool CanFile => State == TrackerConnectionState.Active && CreateIssueEnabled;
}

/// <summary>The statements of issue filing. Every call runs inside the caller's tenant transaction.</summary>
internal interface ITrackerFilingStore
{
    /// <summary>The manual result of this project, or null.</summary>
    Task<TrackerManualSource?> FindManualSourceAsync(Guid projectId, Guid resultId, CancellationToken ct);

    Task<TrackerStoredTarget> FindTargetAsync(Guid projectId, Guid connectionId, CancellationToken ct);

    /// <summary>The connection's write state, locked against a withdrawal until the unit ends; null when gone.</summary>
    Task<TrackerWriteState?> LockWriteStateAsync(Guid projectId, Guid connectionId, CancellationToken ct);

    /// <summary>The filing that holds this connection and source (any state but refused), or null.</summary>
    Task<TrackerIssueOperation?> FindBySourceAsync(
        Guid projectId, Guid connectionId, TrackerIssueSource source, CancellationToken ct);

    Task<TrackerIssueOperation?> FindAsync(Guid projectId, Guid operationId, CancellationToken ct);

    Task<TrackerIssueOperation?> LockAsync(Guid projectId, Guid operationId, CancellationToken ct);

    /// <summary>Inserts the reservation; false when another filing already holds the connection and source.</summary>
    Task<bool> TryReserveAsync(TrackerIssueOperation operation, CancellationToken ct);

    /// <summary>Claims the one dispatch of a reservation.</summary>
    Task<bool> TryMarkDispatchedAsync(Guid projectId, Guid operationId, DateTimeOffset now, CancellationToken ct);

    /// <summary>Moves a filing from <paramref name="from"/>; false when it is no longer there.</summary>
    Task<bool> SetStateAsync(
        Guid projectId, Guid operationId, string from, string to, string? refusalReason, CancellationToken ct);

    /// <summary>Stores the created issue as a bug item, links the source's live case and marks the filing created.</summary>
    Task StoreCreatedAsync(TrackerIssueOperation locked, TrackerIssueRef issue, CancellationToken ct);
}
