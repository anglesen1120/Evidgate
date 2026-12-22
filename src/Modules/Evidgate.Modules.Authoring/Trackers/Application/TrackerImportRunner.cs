using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// Runs the page loop of one import: provider reads with throttle waits and one deadline, write units through the
/// caller's sink, the item cap and the parent-link flush units. Provider reads and waits sit between units, never inside.
/// </summary>
/// <param name="time">The clock for waits and the deadline.</param>
internal sealed class TrackerImportRunner(TimeProvider time)
{
    private static readonly TimeSpan MinWait = TimeSpan.FromSeconds(1);

    /// <summary>Reads and writes the selection until the end, the cap, a throttle that does not clear, the deadline or a refusal.</summary>
    /// <param name="request">What to read and where to resume.</param>
    /// <param name="sink">Commits one write unit in its own transaction.</param>
    /// <param name="limits">The bounds of the run.</param>
    /// <param name="ct">Cancellation.</param>
    internal async Task<TrackerRunEnd> RunAsync(
        TrackerRunRequest request,
        TrackerPageSink sink,
        TrackerImportLimits limits,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(limits);

        using var deadline = new CancellationTokenSource(limits.Deadline, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, ct);
        var deadlineAt = time.GetUtcNow() + limits.Deadline;
        var state = new RunState(new ImportTally { Read = request.ReadBefore }, request.Pending.ToList(), request.Cursor);
        if (state.Tally.Read >= limits.MaxItems)
        {
            return state.End("item_cap", null, null);
        }

        while (true)
        {
            var result = await ReadPageAsync(
                request.Source, request.AccessToken, request.Filter, state.Cursor, deadlineAt, limits, linked.Token, ct).ConfigureAwait(false);
            if (result is not ImportPageResult.Page page)
            {
                var reason = StopReason(result);
                return state.End(reason, result, null);
            }

            var room = limits.MaxItems - state.Tally.Read;
            var truncated = page.Issues.Count > room;
            var pageCursor = state.Cursor;
            var resume = truncated ? pageCursor : page.NextCursor ?? pageCursor;
            var applied = await ApplyPageAsync(
                request, sink, limits, page, [.. page.Issues.Take(room)], resume, deadlineAt, state, ct).ConfigureAwait(false);
            if (applied.Error is { } error)
            {
                return state.End(ApplyStopReason(error), null, error);
            }

            if (applied.OutOfTime)
            {
                return state.End("deadline", null, null);
            }

            if (truncated)
            {
                return state.End("item_cap", null, null);
            }

            state.Cursor = page.NextCursor;
            if (state.Cursor is null)
            {
                return state.End(null, null, null);
            }

            if (state.Tally.Read >= limits.MaxItems)
            {
                return state.End("item_cap", null, null);
            }
        }
    }

    // The page's own cursor re-reads it idempotently when the cap cut it or a flush unit stopped out of time.
    private async ValueTask<ApplyOutcome> ApplyPageAsync(
        TrackerRunRequest request,
        TrackerPageSink sink,
        TrackerImportLimits limits,
        ImportPageResult.Page page,
        IReadOnlyList<ImportedIssue> issues,
        string? resumeCursor,
        DateTimeOffset deadlineAt,
        RunState state,
        CancellationToken ct)
    {
        var units = 0;
        var pending = state.Pending;
        var write = new TrackerPageWrite(issues, pending, issues.Count + page.Skipped, page.Skipped, resumeCursor);
        var applied = await sink(write, ct).ConfigureAwait(false);
        while (true)
        {
            if (!applied.IsSuccess)
            {
                state.Units += units;
                state.Pending = pending;
                return new ApplyOutcome(pending, units, applied.Error!, false);
            }

            Add(state.Tally, applied.Value.Tally);
            if (units++ == 0)
            {
                state.Tally.Read += issues.Count + page.Skipped;
                state.Tally.Skipped += page.Skipped;
            }

            pending = [.. applied.Value.Unresolved];
            if (applied.Value.Deferred <= 0)
            {
                state.Units += units;
                state.Pending = pending;
                return new ApplyOutcome(pending, units, null, false);
            }

            // Past the deadline only a backlog a cursor can carry is left for later; a larger one is finished here.
            if (request.StopFlushingAtDeadline
                && time.GetUtcNow() >= deadlineAt
                && TrackerImportCursor.TryWrite(state.Cursor, pending, out _))
            {
                state.Units += units;
                state.Pending = pending;
                return new ApplyOutcome(pending, units, null, true);
            }

            write = new TrackerPageWrite([], pending, 0, 0, resumeCursor);
            applied = await sink(write, ct).ConfigureAwait(false);
        }
    }

    // One page with the throttle waits and the deadline; the deadline token reaches only the source and the waits.
    internal async Task<ImportPageResult> ReadPageAsync(
        ITrackerImportSource source,
        string accessToken,
        TrackerImportFilter filter,
        string? cursor,
        DateTimeOffset deadlineAt,
        TrackerImportLimits limits,
        CancellationToken readToken,
        CancellationToken ct)
    {
        try
        {
            for (var waits = 0; ; waits++)
            {
                var result = await source.FetchPageAsync(accessToken, filter, cursor, readToken)
                    .ConfigureAwait(false);
                if (result is not ImportPageResult.Throttled throttled || waits >= limits.MaxThrottleWaits)
                {
                    return result;
                }

                // A wait the provider asks for that cannot finish before the deadline would only be an early retry.
                var wait = throttled.RetryAfter < MinWait ? MinWait : throttled.RetryAfter;
                if (wait > deadlineAt - time.GetUtcNow())
                {
                    return throttled;
                }

                await Task.Delay(wait, time, readToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ImportPageResult.Failed("deadline");
        }
    }

    private static string StopReason(ImportPageResult result) => result switch
    {
        ImportPageResult.Throttled => "throttled",
        ImportPageResult.Failed { Category: { Length: > 0 } category } => category,
        _ => "unavailable",
    };

    private static string ApplyStopReason(Error error) => error.Retryable || error.Status == 412 ? "unavailable" : "failed";

    private static void Add(ImportTally total, ImportTally page)
    {
        total.Created += page.Created;
        total.Updated += page.Updated;
        total.Unchanged += page.Unchanged;
        total.ItemsOnly += page.ItemsOnly;
        total.Skipped += page.Skipped;
    }

    /// <summary>What one page's units did: the pending children left, units committed, the failure and whether flushing stopped.</summary>
    private sealed record ApplyOutcome(List<PendingParent> Pending, int Units, Error? Error, bool OutOfTime);

    private sealed class RunState(ImportTally tally, List<PendingParent> pending, string? cursor)
    {
        internal ImportTally Tally { get; } = tally;

        internal List<PendingParent> Pending { get; set; } = pending;

        internal string? Cursor { get; set; } = cursor;

        internal int Units { get; set; }

        internal TrackerRunEnd End(string? stopReason, ImportPageResult? refusal, Error? applyError) =>
            new(Tally, Pending, Cursor, stopReason, refusal, applyError, Units);
    }
}
