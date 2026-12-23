using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>What one run holds in memory: the claim, the checkpoint and what it has committed so far.</summary>
internal sealed class SyncRun
{
    /// <summary>The lease stamp this claim wrote; another claim of the same run id writes another one.</summary>
    internal DateTimeOffset LeaseUntil { get; init; }

    internal SyncRun(TrackerSyncPayload payload, Guid runId, TrackerSelection selection, string? cursor, List<PendingParent> pending, SyncRunCounts counts, long startedAt)
    {
        Payload = payload;
        RunId = runId;
        Selection = selection;
        Cursor = cursor;
        Pending = pending;
        Counts = counts;
        StartedAt = startedAt;
    }

    internal TrackerSyncPayload Payload { get; }

    internal Guid RunId { get; }

    internal TrackerSelection Selection { get; }

    internal TrackerProvider Provider { get; set; } = TrackerProvider.Linear;

    internal string? Cursor { get; set; }

    internal List<PendingParent> Pending { get; set; }

    internal SyncRunCounts Counts { get; set; }

    internal long StartedAt { get; }

    internal int CommittedUnits { get; set; }

    /// <summary>Why the sink refused a unit, when it did; the runner only reports that the sink failed.</summary>
    internal string? SinkStop { get; set; }

    internal TimeSpan? ThrottleWait { get; set; }
}

/// <summary>What the claim returned, plus the checkpoint whether or not it is resumable.</summary>
internal sealed record SyncRunClaim(TrackerSelection Selection, DateTimeOffset LeaseUntil, string? Cursor, List<PendingParent> Pending, SyncRunCounts Counts);

/// <summary>
/// The scan counters stored in <c>scan_counts</c> and the last counts stored in <c>last_counts</c>. The selection hash
/// travels only in the scan row: it ties a checkpoint to the selection it was read for, so a changed filter never
/// resumes the old cursor.
/// </summary>
internal sealed class SyncRunCounts
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [JsonPropertyName("read")]
    public int Read { get; set; }

    [JsonPropertyName("created")]
    public int Created { get; set; }

    [JsonPropertyName("updated")]
    public int Updated { get; set; }

    [JsonPropertyName("unchanged")]
    public int Unchanged { get; set; }

    [JsonPropertyName("items_only")]
    public int ItemsOnly { get; set; }

    [JsonPropertyName("skipped")]
    public int Skipped { get; set; }

    [JsonPropertyName("removed")]
    public int Removed { get; set; }

    [JsonPropertyName("sel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SelectionHash { get; set; }

    internal static SyncRunCounts Parse(string json) =>
        string.IsNullOrWhiteSpace(json) ? new() : JsonSerializer.Deserialize<SyncRunCounts>(json, Json) ?? new();

    internal SyncRunCounts Copy() => new()
    {
        Read = Read,
        Created = Created,
        Updated = Updated,
        Unchanged = Unchanged,
        ItemsOnly = ItemsOnly,
        Skipped = Skipped,
        Removed = Removed,
        SelectionHash = SelectionHash,
    };

    internal SyncRunCounts After(TrackerPageWrite write, ImportTally tally)
    {
        var next = Copy();
        next.Read += write.Read;
        next.Created += tally.Created;
        next.Updated += tally.Updated;
        next.Unchanged += tally.Unchanged;
        next.ItemsOnly += tally.ItemsOnly;
        next.Skipped += tally.Skipped + write.Dropped;
        return next;
    }

    internal SyncRunCounts WithRemoved(int removed)
    {
        var next = Copy();
        next.Removed = removed;
        return next;
    }

    /// <summary>The scan counters, including the selection hash the checkpoint belongs to.</summary>
    internal string ScanJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The seven public counts only: the selection hash never leaks into the status row.</summary>
    internal string LastJson()
    {
        var copy = Copy();
        copy.SelectionHash = null;
        return JsonSerializer.Serialize(copy, Json);
    }
}

/// <summary>Wire form of the waiting children, bounded by the column's own size limit.</summary>
internal static class SyncPendingJson
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>The stored <c>scan_pending</c> cap is 2 MiB; this keeps margin for jsonb's text form.</summary>
    private const int MaxBytes = 1_500_000;

    internal static List<PendingParent> Parse(string json) =>
        string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<PendingParent>>(json, Json) ?? [];

    /// <summary>The serialized list, or null when it could not fit the scan row's bound.</summary>
    internal static string? TryWrite(IReadOnlyCollection<PendingParent> pending)
    {
        if (pending.Count == 0)
        {
            return "[]";
        }

        var json = JsonSerializer.Serialize(pending, Json);
        return Encoding.UTF8.GetByteCount(json) <= MaxBytes ? json : null;
    }
}

/// <summary>How a finished run is recorded.</summary>
internal sealed record SyncRunDecision(
    string Outcome,
    string? Reason,
    DateTimeOffset NextAt,
    bool ClearScan,
    bool Completed,
    bool MarkRemoved);

/// <summary>The outcome vocabulary and the timing rules of a finished (or stopped) scan.</summary>
internal static class SyncRunRules
{
    internal static readonly TimeSpan LeaseLength = TimeSpan.FromSeconds(300);

    internal static readonly TimeSpan ThrottleFloor = TimeSpan.FromMinutes(15);

    internal static readonly TimeSpan RetryShort = TimeSpan.FromMinutes(1);

    internal static readonly TimeSpan UnavailableWait = TimeSpan.FromMinutes(15);

    internal static readonly TimeSpan InvalidCursorWait = TimeSpan.FromMinutes(5);

    private static readonly HashSet<string> StopReasons = new(StringComparer.Ordinal)
    {
        "throttled", "deadline", "item_cap", "unavailable", "unauthorized", "forbidden", "needs_reauth", "disconnected",
        "selection_changed", "superseded", "conflict", "resource_not_offered", "invalid_filter", "invalid_cursor",
        "invalid_response", "parent_overflow", "failed",
    };

    /// <summary>A runner stop label, or null when the scan read every page; an unknown label is a plain failure.</summary>
    internal static string? Normalize(string? stopReason) =>
        stopReason is null ? null : StopReasons.Contains(stopReason) ? stopReason : "failed";

    /// <summary>The safe category of a failed apply: contention retries soon, a precondition conflict keeps the checkpoint.</summary>
    internal static string ApplyReason(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);

        if (error.Retryable || error.Code == ApiErrorCode.Unavailable)
        {
            return "unavailable";
        }

        return error.Status switch
        {
            412 => "conflict",
            404 => "disconnected",
            _ when error.Code == ApiErrorCode.TrackerReauthRequired => "needs_reauth",
            _ => "failed",
        };
    }

    internal static SyncRunDecision Decide(SyncRun run, string? stop, DateTimeOffset now)
    {
        var daily = TrackerSyncSchedule.NextDaily(run.Payload.ConnectionId, now);
        var committed = run.CommittedUnits;

        if (stop is null)
        {
            var skipped = run.Counts.Skipped > 0;
            var canMark = !skipped && !TrackerSelectionSql.HasOwnOrderBy(run.Selection.Filter.Query);
            return new SyncRunDecision(
                "completed",
                skipped ? "skipped_items" : null,
                daily,
                ClearScan: true,
                Completed: true,
                MarkRemoved: canMark);
        }

        return stop switch
        {
            "throttled" => new SyncRunDecision("partial", stop, now + MaxThrottle(run.ThrottleWait ?? TimeSpan.Zero), ClearScan: false, Completed: false, MarkRemoved: false),
            "deadline" => new SyncRunDecision("partial", stop, now + RetryShort, ClearScan: false, Completed: false, MarkRemoved: false),
            "unavailable" => new SyncRunDecision(committed > 0 ? "partial" : "failed", stop, now + UnavailableWait, ClearScan: false, Completed: false, MarkRemoved: false),
            "conflict" => new SyncRunDecision(committed > 0 ? "partial" : "failed", stop, now + UnavailableWait, ClearScan: false, Completed: false, MarkRemoved: false),
            "item_cap" or "parent_overflow" => new SyncRunDecision("partial", stop, daily, ClearScan: true, Completed: false, MarkRemoved: false),
            "invalid_cursor" => new SyncRunDecision(committed > 0 ? "partial" : "failed", stop, now + InvalidCursorWait, ClearScan: true, Completed: false, MarkRemoved: false),
            "invalid_response" => new SyncRunDecision(committed > 0 ? "partial" : "failed", stop, daily, ClearScan: true, Completed: false, MarkRemoved: false),
            "selection_changed" => new SyncRunDecision("partial", stop, daily, ClearScan: true, Completed: false, MarkRemoved: false),
            _ => new SyncRunDecision("failed", stop, daily, ClearScan: true, Completed: false, MarkRemoved: false),
        };
    }

    private static TimeSpan MaxThrottle(TimeSpan retryAfter) =>
        retryAfter > ThrottleFloor ? retryAfter : ThrottleFloor;
}
