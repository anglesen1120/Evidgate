using System.Text.Json;
using Cronos;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// What a connection was last imported with, as stored: the filter, its canonical JSON and the hash that says whether
/// two imports asked for the same set of issues.
/// </summary>
internal sealed record TrackerSelection(TrackerImportFilter Filter, string Json, string Hash)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    internal static TrackerSelection Of(TrackerImportFilter filter)
    {
        var json = JsonSerializer.Serialize(filter, Options);
        return new TrackerSelection(filter, json, RequirementRules.ContentHash(json));
    }

    /// <summary>The stored selection; the hash is the stored one, since jsonb does not keep the text as written.</summary>
    internal static TrackerSelection FromStored(string json, string hash) =>
        new(JsonSerializer.Deserialize<TrackerImportFilter>(json, Options)!, json, hash);
}

/// <summary>The daily time of a connection's scheduled sync: a Cronos expression spread over the day by connection id.</summary>
internal static class TrackerSyncSchedule
{
    internal static DateTimeOffset NextDaily(Guid connectionId, DateTimeOffset now)
    {
        Span<byte> id = stackalloc byte[16];
        connectionId.TryWriteBytes(id);
        var daily = CronExpression.Parse(string.Create(
            System.Globalization.CultureInfo.InvariantCulture, $"{id[15] % 60} {id[14] % 24} * * *"));
        return daily.GetNextOccurrence(now, TimeZoneInfo.Utc)!.Value;
    }
}

/// <summary>The task names and keys of the sync job and its platform sweep.</summary>
internal static class TrackerSyncTasks
{
    internal const string RunType = "authoring_tracker_sync";

    /// <summary>A queue of its own: a run may take minutes and must not hold back the default queue.</summary>
    internal const string RunQueue = "tracker_sync";

    internal const string SweepType = "authoring_tracker_sync_sweep";

    internal static string IdempotencyKey(Guid runId) => $"authoring:tracker-sync:{runId:D}";
}

/// <summary>One queued run. <paramref name="RunId"/> must still own the connection's claim when the task starts.</summary>
internal sealed record TrackerSyncPayload(Guid OrgId, Guid ProjectId, Guid ConnectionId, Guid RunId);

internal enum TrackerSyncTrigger { Manual, Scheduled }

/// <summary>A usable access token, or why there is none.</summary>
internal abstract record TrackerTokenResult
{
    internal sealed record Usable(TrackerProvider Provider, string AccessToken) : TrackerTokenResult
    {
        /// <summary>The type name only: a printed record must never carry a token.</summary>
        public override string ToString() => nameof(Usable);
    }

    /// <summary>The grant is gone; the connection is <c>needs_reauth</c> and no provider call may follow.</summary>
    internal sealed record NeedsReauth : TrackerTokenResult;

    /// <summary>The provider could not be reached, or another caller's refresh has not finished; try again later.</summary>
    internal sealed record Unavailable : TrackerTokenResult;

    /// <summary>No live connection with that id in the project.</summary>
    internal sealed record Gone : TrackerTokenResult;
}

internal interface ITrackerTokenSource
{
    /// <summary>
    /// The connection's access token, refreshed when it has expired or equals <paramref name="rejectedToken"/> (the one
    /// the provider just refused). Call it outside any open tenant scope: it opens its own short units and calls the
    /// provider between them.
    /// </summary>
    Task<TrackerTokenResult> GetAsync(Guid orgId, Guid projectId, Guid connectionId, string? rejectedToken, CancellationToken cancellationToken);
}

/// <summary>What one run of pages reads: where it starts and what it already holds.</summary>
internal sealed record TrackerRunRequest(
    ITrackerImportSource Source,
    string AccessToken,
    TrackerImportFilter Filter,
    string? Cursor,
    IReadOnlyList<PendingParent> Pending,
    int ReadBefore,
    bool StopFlushingAtDeadline);

/// <summary>
/// One write unit of a run. <paramref name="Read"/> counts the page's issues and dropped ones and is zero on a unit that
/// only flushes held-back parent links. <paramref name="ResumeCursor"/> is the cursor a later run continues from once
/// this unit commits: the next page's, or this page's own when it is the last one.
/// </summary>
internal sealed record TrackerPageWrite(
    IReadOnlyList<ImportedIssue> Issues,
    IReadOnlyList<PendingParent> Pending,
    int Read,
    int Dropped,
    string? ResumeCursor);

/// <summary>Commits one write unit in its own tenant transaction.</summary>
internal delegate ValueTask<Result<PageOutcome>> TrackerPageSink(TrackerPageWrite write, CancellationToken cancellationToken);

/// <summary>
/// How a run ended. A null <paramref name="StopReason"/> means every page of the selection was read and written; else it
/// is <c>throttled</c>, <c>deadline</c>, <c>item_cap</c> or the source's refusal category, or an apply failure in
/// <paramref name="ApplyError"/>. <paramref name="Cursor"/> is where a continuation would start.
/// </summary>
internal sealed record TrackerRunEnd(
    ImportTally Tally,
    List<PendingParent> Pending,
    string? Cursor,
    string? StopReason,
    ImportPageResult? Refusal,
    Error? ApplyError,
    int CommittedUnits);

/// <summary>Who and what one page write is for.</summary>
internal sealed record TrackerPageTarget(
    Guid OrgId,
    Guid ProjectId,
    Guid ConnectionId,
    Guid? MembershipId,
    TrackerProvider Provider,
    TrackerSelection Selection,
    AuditActor Actor);
