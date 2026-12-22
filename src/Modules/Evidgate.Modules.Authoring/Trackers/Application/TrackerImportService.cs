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
/// proves permission and ownership before the token is read; nothing is ever marked removed here.
/// </summary>
/// <param name="mediator">Sends the units.</param>
/// <param name="sources">The registered provider sources.</param>
/// <param name="tokens">The token source, called outside any transaction after the Begin command proved ownership.</param>
/// <param name="time">The clock for waits and the deadline.</param>
/// <param name="limits">Optional bounds; the defaults apply when none is registered.</param>
internal sealed class TrackerImportService(
    IMediator mediator,
    IEnumerable<ITrackerImportSource> sources,
    ITrackerTokenSource tokens,
    TimeProvider time,
    TrackerImportLimits? limits = null)
{
    private const int ExcerptCodePoints = 300;

    private readonly TrackerImportLimits bounds = limits ?? new TrackerImportLimits();
    private readonly TrackerImportRunner runner = new(time);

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

        var token = await TokenAsync(begun.Value, cancellationToken).ConfigureAwait(false);
        if (!token.IsSuccess)
        {
            return Result.Failure<TrackerResourceResponse>(token.Error!);
        }

        using var deadline = new CancellationTokenSource(bounds.Deadline, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        try
        {
            var resources = await source.ListResourcesAsync(token.Value, linked.Token).ConfigureAwait(false);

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

        var request = TrackerImportInput.Parse(body);
        var source = SourceFor(begun.Value);
        if (!request.IsSuccess || source is null)
        {
            return Result.Failure<TrackerImportPreviewResponse>(request.Error ?? AuthoringErrors.Unavailable());
        }
        if (!TrackerImportCursor.TryRead(request.Value.Cursor, out var resume))
        {
            return Result.Failure<TrackerImportPreviewResponse>(CursorInvalid());
        }

        var token = await TokenAsync(begun.Value, cancellationToken).ConfigureAwait(false);
        if (!token.IsSuccess)
        {
            return Result.Failure<TrackerImportPreviewResponse>(token.Error!);
        }

        using var deadline = new CancellationTokenSource(bounds.Deadline, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        var deadlineAt = time.GetUtcNow() + bounds.Deadline;
        var read = await runner.ReadPageAsync(
            source, token.Value, request.Value.Filter, resume.ProviderCursor, deadlineAt, bounds, linked.Token, cancellationToken).ConfigureAwait(false);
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

        var request = TrackerImportInput.Parse(body);
        var source = SourceFor(begun.Value);
        if (!request.IsSuccess || source is null)
        {
            return Result.Failure<TrackerImportResponse>(request.Error ?? AuthoringErrors.Unavailable());
        }
        if (!TrackerImportCursor.TryRead(request.Value.Cursor, out var resume))
        {
            return Result.Failure<TrackerImportResponse>(CursorInvalid());
        }

        var token = await TokenAsync(begun.Value, cancellationToken).ConfigureAwait(false);
        if (!token.IsSuccess)
        {
            return Result.Failure<TrackerImportResponse>(token.Error!);
        }

        return await RunAsync(source, begun.Value, request.Value, resume, token.Value, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<Result<TrackerImportResponse>> RunAsync(
        ITrackerImportSource source,
        TrackerImportSession session,
        TrackerImportInput request,
        TrackerImportCursor resume,
        string accessToken,
        CancellationToken cancellationToken)
    {
        var selection = TrackerSelection.Of(request.Filter);
        var runRequest = new TrackerRunRequest(
            source, accessToken, request.Filter, resume.ProviderCursor, resume.Pending, ReadBefore: 0, StopFlushingAtDeadline: true);
        TrackerPageSink sink = (write, token) => SendApplyAsync(session, selection, write, token);
        var end = await runner.RunAsync(runRequest, sink, bounds, cancellationToken).ConfigureAwait(false);
        return SummariseRun(end);
    }

    // A page already committed keeps its progress and cursor and the caller retries from there; before the first one it is an error.
    internal static Result<TrackerImportResponse> SummariseRun(TrackerRunEnd end)
    {
        if (end.ApplyError is { } applyError)
        {
            // A 412 after committed pages is reported as partial progress too: the written pages stay and a re-import is idempotent.
            return end.CommittedUnits > 0 && (applyError.Retryable || applyError.Status == 412)
                ? Result.Success(Summarise(end.Tally, end.Pending, end.Cursor, "unavailable"))
                : Result.Failure<TrackerImportResponse>(applyError);
        }

        if (end.Refusal is { } refusal)
        {
            var reason = LegacyStopReason(refusal);
            return end.CommittedUnits == 0 && (reason is "unavailable" or "unauthorized")
                ? Result.Failure<TrackerImportResponse>(Refusal(refusal))
                : Result.Success(Summarise(end.Tally, end.Pending, end.Cursor, reason));
        }

        return Result.Success(Summarise(end.Tally, end.Pending, end.Cursor, end.StopReason));
    }

    // The manual response keeps its narrow stop vocabulary; the runner reports the source's own category.
    private static string LegacyStopReason(ImportPageResult result) => result switch
    {
        ImportPageResult.Throttled => "throttled",
        ImportPageResult.Failed { Category: "deadline" } => "deadline",
        ImportPageResult.Failed { Category: "unauthorized" or "forbidden" } => "unauthorized",
        _ => "unavailable",
    };

    private async ValueTask<Result<PageOutcome>> SendApplyAsync(
        TrackerImportSession session,
        TrackerSelection selection,
        TrackerPageWrite write,
        CancellationToken cancellationToken)
    {
        try
        {
            return await mediator.Send(
                new ApplyTrackerImportPageCommand(
                    session.ProjectId, session.ConnectionId, session.Provider, selection, write.Issues, write.Pending, bounds.MaxLinksPerUnit),
                cancellationToken).ConfigureAwait(false);
        }
        // The audit rows are written after the handler, so their lock conflict surfaces here; earlier pages stay reported.
        catch (AuditBusyException)
        {
            return Result.Failure<PageOutcome>(AuthoringErrors.Unavailable());
        }
    }

    private async ValueTask<Result<string>> TokenAsync(TrackerImportSession session, CancellationToken cancellationToken)
    {
        var result = await tokens.GetAsync(session.OrgId, session.ProjectId, session.ConnectionId, rejectedToken: null, cancellationToken)
            .ConfigureAwait(false);
        return result switch
        {
            TrackerTokenResult.Usable usable when usable.Provider == session.Provider => Result.Success(usable.AccessToken),
            TrackerTokenResult.NeedsReauth => Result.Failure<string>(TrackerErrors.ReauthRequired),
            TrackerTokenResult.Gone => Result.Failure<string>(TrackerErrors.ConnectionNotFound),
            _ => Result.Failure<string>(AuthoringErrors.Unavailable()),
        };
    }

    private ITrackerImportSource? SourceFor(TrackerImportSession session) =>
        sources.FirstOrDefault(source => source.Provider == session.Provider);

    // The category is a fixed vocabulary; neither a body nor a token ever reaches the error.
    private static Error Refusal(ImportPageResult result) => result switch
    {
        ImportPageResult.Failed { Category: "unauthorized" or "forbidden" } => TrackerErrors.ReauthRequired,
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
