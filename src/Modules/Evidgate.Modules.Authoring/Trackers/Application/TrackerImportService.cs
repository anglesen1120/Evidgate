using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>The bounds of one import run; the defaults are the contract, tests narrow them to stay small.</summary>
internal sealed record TrackerImportLimits
{
    /// <summary>The most issues one import reads.</summary>
    public int MaxItems { get; init; } = 5_000;

    /// <summary>How many times a throttled page is waited for before the run stops partial.</summary>
    public int MaxThrottleWaits { get; init; } = 3;

    /// <summary>The wall-clock bound of provider reads, waits and page units in one run; below the proxy's 60 s timeout.</summary>
    public TimeSpan Deadline { get; init; } = TimeSpan.FromSeconds(45);

    /// <summary>The most parent links one page transaction writes; further waiting children flush in short units.</summary>
    public int MaxLinksPerUnit { get; init; } = 200;
}

/// <summary>
/// Reads a connection's issues through its provider source and writes them page by page. Each Mediator message opens its
/// own short tenant transaction, so the provider read and any wait sit between units, never inside one. The first unit
/// proves permission and ownership before the token is decrypted; nothing is ever marked removed here.
/// </summary>
/// <param name="mediator">Sends the units.</param>
/// <param name="sources">The registered provider sources.</param>
/// <param name="time">The clock for waits and the deadline.</param>
/// <param name="limits">Optional bounds; the defaults apply when none is registered.</param>
internal sealed class TrackerImportService(
    IMediator mediator,
    IEnumerable<ITrackerImportSource> sources,
    TimeProvider time,
    TrackerImportLimits? limits = null)
{
    private const int ExcerptCodePoints = 300;
    private static readonly TimeSpan MinWait = TimeSpan.FromSeconds(1);

    private readonly TrackerImportLimits bounds = limits ?? new TrackerImportLimits();

    /// <summary>The resources the connection's token may read.</summary>
    /// <param name="projectId">The project from the route.</param>
    /// <param name="connectionId">The connection from the route.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async ValueTask<Result<TrackerResourceResponse>> ListResourcesAsync(Guid projectId, Guid connectionId, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ListResourcesAsync));

        var begun = await mediator.Send(new BeginTrackerReadQuery(projectId, connectionId), cancellationToken).ConfigureAwait(false);
        if (!begun.IsSuccess)
        {
            return Result.Failure<TrackerResourceResponse>(begun.Error!);
        }

        var source = SourceFor(begun.Value);
        if (source is null)
        {
            return Result.Failure<TrackerResourceResponse>(AuthoringErrors.Unavailable());
        }

        using var deadline = new CancellationTokenSource(bounds.Deadline, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        try
        {
            var resources = await source.ListResourcesAsync(begun.Value.AccessToken, linked.Token).ConfigureAwait(false);

            return resources is null
                ? Result.Failure<TrackerResourceResponse>(AuthoringErrors.Unavailable())
                : Result.Success(new TrackerResourceResponse([.. resources.Select(resource => new TrackerResourceDto(resource.Id, resource.Name))]));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Result.Failure<TrackerResourceResponse>(AuthoringErrors.Unavailable());
        }
    }

    /// <summary>Reads one page and answers what an import would do with it; nothing is stored.</summary>
    /// <param name="projectId">The project from the route.</param>
    /// <param name="connectionId">The connection from the route.</param>
    /// <param name="body">The parsed body.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async ValueTask<Result<TrackerImportPreviewResponse>> PreviewAsync(Guid projectId, Guid connectionId, JsonElement body, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(PreviewAsync));

        var begun = await mediator.Send(new BeginTrackerReadQuery(projectId, connectionId), cancellationToken).ConfigureAwait(false);
        if (!begun.IsSuccess)
        {
            return Result.Failure<TrackerImportPreviewResponse>(begun.Error!);
        }

        var request = TrackerImportRequest.Parse(body);
        var source = SourceFor(begun.Value);
        if (!request.IsSuccess || source is null)
        {
            return Result.Failure<TrackerImportPreviewResponse>(request.Error ?? AuthoringErrors.Unavailable());
        }
        if (!TrackerImportCursor.TryRead(request.Value.Cursor, out var resume))
        {
            return Result.Failure<TrackerImportPreviewResponse>(CursorInvalid());
        }

        using var deadline = new CancellationTokenSource(bounds.Deadline, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        var deadlineAt = time.GetUtcNow() + bounds.Deadline;
        var read = await ReadPageAsync(source, begun.Value, request.Value, resume.ProviderCursor, deadlineAt, linked.Token, cancellationToken).ConfigureAwait(false);
        if (read is not ImportPageResult.Page page)
        {
            return Result.Failure<TrackerImportPreviewResponse>(Refusal(read));
        }

        var items = page.Issues.Select(TrackerIssueShape.Clean).OfType<ImportedIssue>().Select(ToPreview).ToArray();

        return Result.Success(new TrackerImportPreviewResponse(items, page.NextCursor));
    }

    /// <summary>Imports from the cursor on until the end, the item cap, a throttle that does not clear, or the deadline.</summary>
    /// <param name="projectId">The project from the route.</param>
    /// <param name="connectionId">The connection from the route.</param>
    /// <param name="body">The parsed body.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async ValueTask<Result<TrackerImportResponse>> ImportAsync(Guid projectId, Guid connectionId, JsonElement body, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ImportAsync));

        var begun = await mediator.Send(new BeginTrackerImportCommand(projectId, connectionId), cancellationToken).ConfigureAwait(false);
        if (!begun.IsSuccess)
        {
            return Result.Failure<TrackerImportResponse>(begun.Error!);
        }

        var request = TrackerImportRequest.Parse(body);
        var source = SourceFor(begun.Value);
        if (!request.IsSuccess || source is null)
        {
            return Result.Failure<TrackerImportResponse>(request.Error ?? AuthoringErrors.Unavailable());
        }
        if (!TrackerImportCursor.TryRead(request.Value.Cursor, out var resume))
        {
            return Result.Failure<TrackerImportResponse>(CursorInvalid());
        }

        return await RunAsync(source, begun.Value, request.Value, resume, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<Result<TrackerImportResponse>> RunAsync(
        ITrackerImportSource source,
        TrackerImportSession session,
        TrackerImportRequest request,
        TrackerImportCursor resume,
        CancellationToken cancellationToken)
    {
        // One deadline for the whole run; it cancels provider reads and waits; flush units stop once the rest fits a cursor.
        using var deadline = new CancellationTokenSource(bounds.Deadline, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        var deadlineAt = time.GetUtcNow() + bounds.Deadline;
        var tally = new ImportTally();
        var pending = resume.Pending.ToList();
        var cursor = resume.ProviderCursor;
        var pages = 0;
        while (true)
        {
            var result = await ReadPageAsync(source, session, request, cursor, deadlineAt, linked.Token, cancellationToken).ConfigureAwait(false);
            if (result is not ImportPageResult.Page page)
            {
                // A throttle or deadline keeps what was written; any other refusal is only an error before the first page.
                var reason = StopReason(result);
                return pages == 0 && (reason is "unavailable" or "unauthorized")
                    ? Result.Failure<TrackerImportResponse>(Refusal(result))
                    : Result.Success(Summarise(tally, pending, cursor, reason));
            }

            var room = bounds.MaxItems - tally.Read;
            var truncated = page.Issues.Count > room;
            var applied = await ApplyPageAsync(tally, session, request, [.. page.Issues.Take(room)], page.Skipped, pending, rest => time.GetUtcNow() >= deadlineAt && TrackerImportCursor.TryWrite(cursor, rest, out _), cancellationToken).ConfigureAwait(false);
            pages += applied.Units;
            pending = applied.Pending;
            if (applied.Error is { } applyError)
            {
                return ApplyFailure(tally, pending, cursor, pages, applyError);
            }

            // Links still held back: the page's own cursor reads it again, which is idempotent.
            if (applied.OutOfTime)
            {
                return Result.Success(Summarise(tally, pending, cursor, "deadline"));
            }
            // A page cut by the cap resumes at its own cursor, so the unread rest is read again later and deduped.
            if (truncated)
            {
                return Result.Success(Summarise(tally, pending, cursor, "item_cap"));
            }

            cursor = page.NextCursor;
            if (cursor is null)
            {
                return Result.Success(Summarise(tally, pending, null, null));
            }

            if (tally.Read >= bounds.MaxItems)
            {
                return Result.Success(Summarise(tally, pending, cursor, "item_cap"));
            }
        }
    }

    // A page already committed keeps its progress and cursor and the caller retries from there; before the first one it is an error.
    private static Result<TrackerImportResponse> ApplyFailure(
        ImportTally tally,
        List<PendingParent> pending,
        string? cursor,
        int committed,
        Error error) =>
        committed > 0 && error.Retryable
            ? Result.Success(Summarise(tally, pending, cursor, "unavailable"))
            : Result.Failure<TrackerImportResponse>(error);

    /// <summary>What the page units of one read committed: the pending children left, how many units committed and the failure, if any.</summary>
    private sealed record ApplyOutcome(List<PendingParent> Pending, int Units, Error? Error, bool OutOfTime = false);

    // Applies one page; when the link bound held waiting children back, further empty units flush them before this
    // call returns, so a completed run never leaves a link that a resolved parent could already fill.
    private async ValueTask<ApplyOutcome> ApplyPageAsync(
        ImportTally tally,
        TrackerImportSession session,
        TrackerImportRequest request,
        IReadOnlyList<ImportedIssue> issues,
        int dropped,
        List<PendingParent> pending,
        Func<List<PendingParent>, bool> stopFlushing,
        CancellationToken cancellationToken)
    {
        var units = 0;
        var applied = await SendApplyAsync(session, request, issues, pending, cancellationToken).ConfigureAwait(false);
        while (true)
        {
            if (!applied.IsSuccess)
            {
                return new ApplyOutcome(pending, units, applied.Error!);
            }

            Add(tally, applied.Value.Tally);
            if (units++ == 0)
            {
                tally.Read += issues.Count + dropped;
                tally.Skipped += dropped;
            }

            pending = [.. applied.Value.Unresolved];
            if (applied.Value.Deferred <= 0)
            {
                return new ApplyOutcome(pending, units, null);
            }

            // Past the deadline only a backlog a cursor can carry is left for later; a larger one is finished here.
            if (stopFlushing(pending))
            {
                return new ApplyOutcome(pending, units, null, OutOfTime: true);
            }

            applied = await SendApplyAsync(session, request, [], pending, cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask<Result<PageOutcome>> SendApplyAsync(
        TrackerImportSession session,
        TrackerImportRequest request,
        IReadOnlyList<ImportedIssue> issues,
        IReadOnlyList<PendingParent> pending,
        CancellationToken cancellationToken)
    {
        try
        {
            return await mediator.Send(
                new ApplyTrackerImportPageCommand(
                    session.ProjectId, session.ConnectionId, session.Provider, request.Filter.ResourceId, issues, pending, bounds.MaxLinksPerUnit),
                cancellationToken).ConfigureAwait(false);
        }
        // The audit rows are written after the handler, so their lock conflict surfaces here; earlier pages stay reported.
        catch (AuditBusyException)
        {
            return Result.Failure<PageOutcome>(AuthoringErrors.Unavailable());
        }
    }

    // One page with the throttle waits and the deadline; the deadline token reaches only the source and the waits.
    private async Task<ImportPageResult> ReadPageAsync(
        ITrackerImportSource source,
        TrackerImportSession session,
        TrackerImportRequest request,
        string? cursor,
        DateTimeOffset deadlineAt,
        CancellationToken readToken,
        CancellationToken cancellationToken)
    {
        try
        {
            for (var waits = 0; ; waits++)
            {
                var result = await source.FetchPageAsync(session.AccessToken, request.Filter, cursor, readToken).ConfigureAwait(false);
                if (result is not ImportPageResult.Throttled throttled || waits >= bounds.MaxThrottleWaits)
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
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ImportPageResult.Failed("deadline");
        }
    }

    private ITrackerImportSource? SourceFor(TrackerImportSession session) =>
        sources.FirstOrDefault(source => source.Provider == session.Provider);

    private static string StopReason(ImportPageResult result) => result switch
    {
        ImportPageResult.Throttled => "throttled",
        ImportPageResult.Failed { Category: "deadline" } => "deadline",
        ImportPageResult.Failed { Category: "unauthorized" } => "unauthorized",
        _ => "unavailable",
    };

    // The category is a fixed vocabulary; neither a body nor a token ever reaches the error.
    private static Error Refusal(ImportPageResult result) => result switch
    {
        ImportPageResult.Failed { Category: "unauthorized" } => TrackerErrors.ReauthRequired,
        ImportPageResult.Failed { Category: "resource_not_offered" } => ResourceNotOffered(),
        ImportPageResult.Failed { Category: "invalid_filter" } => AuthoringErrors.Invalid(
            "/query", "invalid_filter", "the provider does not accept this filter"),
        ImportPageResult.Failed { Category: "invalid_cursor" } => CursorInvalid(),
        _ => AuthoringErrors.Unavailable(),
    };

    private static TrackerImportPreviewItem ToPreview(ImportedIssue issue) => new(
        issue.Key,
        TrackerIssueShape.KindCode(issue.Kind),
        issue.Title,
        TrackerIssueShape.Excerpt(issue.Body, ExcerptCodePoints),
        issue.AcceptanceCriteria.Count,
        issue.Kind is TrackerItemKind.Story or TrackerItemKind.Epic ? "requirement" : "tracker_item");

    private static void Add(ImportTally total, ImportTally page)
    {
        total.Created += page.Created;
        total.Updated += page.Updated;
        total.Unchanged += page.Unchanged;
        total.ItemsOnly += page.ItemsOnly;
        total.Skipped += page.Skipped;
    }

    // A continuation is written only for a run that stopped early. When the waiting children do not fit one, there is
    // none at all: a partial list would lose parent links without saying so.
    private static TrackerImportResponse Summarise(ImportTally tally, List<PendingParent> pending, string? cursor, string? stopReason)
    {
        string? continuation = null;
        if (stopReason is not null && !TrackerImportCursor.TryWrite(cursor, pending, out continuation))
        {
            stopReason = "parent_overflow";
        }

        return new TrackerImportResponse(
            tally.Read,
            tally.Created,
            tally.Updated,
            tally.Unchanged,
            tally.ItemsOnly,
            tally.Skipped,
            pending.Count,
            stopReason is not null,
            continuation,
            stopReason);
    }

    /// <summary>The 422 a site or team the connection may not read answers, on the resource field.</summary>
    internal static Error ResourceNotOffered() => AuthoringErrors.Invalid(
        "/resource_id", "not_offered", "the connection's token was not offered that site or team");

    private static Error CursorInvalid() => AuthoringErrors.Invalid("/cursor", "invalid_cursor", "the cursor is not one this import issued");
}
