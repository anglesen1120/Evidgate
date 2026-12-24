using System.Globalization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Trackers.Application;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Modules.Authoring.Endpoints;

/// <summary>
/// The read-only tracker connection routes: start a consent, the browser's return from it, the status list and
/// disconnect. Delegates only bind, send one message and map the <see cref="Result"/>: authorization is each handler's
/// <c>[Permission]</c>, the tenant is the pipeline's, and neither a state, a code nor a token is ever echoed back.
/// </summary>
internal static class AuthoringTrackerEndpoints
{
    internal static void MapAuthoringTrackerEndpoints(RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);

        // The consent starts with a POST that stores nothing about the tracker; the callback is a GET by protocol.
        v1.MapPost("/projects/{p}/tracker-connections/{provider}/authorize", AuthorizeAsync)
            .WithoutRequestBody()
            .Produces<TrackerAuthorizeResponse>(StatusCodes.Status200OK)
            .WithSummary("Start connecting a tracker: answers the provider's consent URL");

        v1.MapGet("/tracker-connections/{provider}/callback", CallbackAsync)
            .Produces<TrackerConnectionDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status302Found)
            .WithSummary("Complete a tracker connection: take the consent, exchange the code and store the connection");

        v1.MapGet("/projects/{p}/tracker-connections", ListAsync)
            .Produces<TrackerConnectionListResponse>(StatusCodes.Status200OK)
            .WithSummary("The project's tracker connections");

        v1.MapDelete("/projects/{p}/tracker-connections/{c}", DisconnectAsync)
            .WithoutRequestBody()
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status200OK)
            .WithSummary("Disconnect a tracker connection and clear its stored tokens");

        // Read-only imports: the delegates read the body, then TrackerImportService sends its units (permission and
        // ownership first, provider reads between units), so none is one mediator message; the scan names them.
        v1.MapGet("/projects/{p}/tracker-connections/{c}/resources", ResourcesAsync)
            .Produces<TrackerResourceResponse>(StatusCodes.Status200OK)
            .WithSummary("The Jira sites or Linear teams the connection's token may read");

        v1.MapPost("/projects/{p}/tracker-connections/{c}/import-preview", PreviewImportAsync)
            .WithJsonBodyLimit()
            .Accepts<TrackerImportRequest>("application/json")
            .Produces<TrackerImportPreviewResponse>(StatusCodes.Status200OK)
            .WithSummary("Read one page of issues and report what an import would do; nothing is stored");

        v1.MapPost("/projects/{p}/tracker-connections/{c}/import", ImportAsync)
            .WithJsonBodyLimit()
            .Accepts<TrackerImportRequest>("application/json")
            .Produces<TrackerImportResponse>(StatusCodes.Status200OK)
            .WithSummary("Import issues as requirements and tracker items; never writes to the tracker");

        // The sync routes: one running sync per connection, claimed in the database; the run itself happens in the
        // Worker, so the request only claims and queues and answers the same status body either way.
        v1.MapPost("/projects/{p}/tracker-connections/{c}/sync", SyncAsync)
            .WithoutRequestBody()
            .Produces<TrackerSyncStatusDto>(StatusCodes.Status202Accepted)
            // Replaces the inferred 200 body of the result type; without it the served document gains extra schemas.
            .Produces(StatusCodes.Status200OK)
            .WithSummary("Queue a sync of the connection's stored selection; coalesces while one is queued or running");

        v1.MapGet("/projects/{p}/tracker-connections/{c}/sync", SyncStatusAsync)
            .Produces<TrackerSyncStatusDto>(StatusCodes.Status200OK)
            .WithSummary("The connection's sync state, times, outcome and counts; no selection text and no token");

        AuthoringTrackerIssueEndpoints.MapAuthoringTrackerIssueEndpoints(v1);
    }

    /// <summary>
    /// The org a callback state names. The browser reaches the callback with a session and no org header, so the host
    /// resolves the tenant from this; membership of that org is proven by the resolution that follows, not here.
    /// </summary>
    /// <param name="state">The untrusted <c>state</c> query value.</param>
    internal static Guid? CallbackOrg(string? state) => TrackerState.Org(state);

    /// <summary>The fixed web path a browser lands on when the callback cannot name a consumed consent.</summary>
    internal const string IncompletePagePath = "/tracker-connection-incomplete";

    /// <summary>Whether the request is a browser navigation: its Accept header names the <c>text/html</c> media type.</summary>
    /// <param name="request">The callback request.</param>
    internal static bool IsBrowserNavigation(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        foreach (var header in request.Headers.Accept)
        {
            if (string.IsNullOrWhiteSpace(header))
            {
                continue;
            }

            foreach (var range in header.Split(','))
            {
                if (MediaTypeHeaderValue.TryParse(range.Trim(), out var media)
                    && string.Equals(media.MediaType.Value, "text/html", StringComparison.OrdinalIgnoreCase)
                    && media.Quality is null or > 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The detail-free browser page: no org, project or outcome, and never a failed or lost consent.</summary>
    /// <param name="context">The callback request whose response carries the redirect headers.</param>
    internal static IResult RedirectToIncompletePage(HttpContext context) => RedirectTo(context, IncompletePagePath);

    private static IResult RedirectTo(HttpContext context, string target)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        return Results.Redirect(target);
    }

    private static Result CallbackAnswer(HttpContext context, TrackerCallbackOutcome outcome)
    {
        if (!IsBrowserNavigation(context.Request))
        {
            return outcome.Result;
        }

        var target = outcome.Return is { } consent ? ReturnPath(consent) : IncompletePagePath;
        return Result.Success<IResult>(RedirectTo(context, target), StatusCodes.Status302Found);
    }

    private static string ReturnPath(TrackerConsentReturn consent) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"/orgs/{consent.OrgId:D}/projects/{consent.ProjectId:D}/trackers?tracker={TrackerProviders.ToWire(consent.Provider)}&consent={ConsentOutcome(consent.Outcome)}");

    private static string ConsentOutcome(TrackerConsentOutcome outcome) => outcome switch
    {
        TrackerConsentOutcome.Connected => "connected",
        TrackerConsentOutcome.Cancelled => "cancelled",
        TrackerConsentOutcome.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };

    private static async Task<Result<TrackerAuthorizeResponse>> AuthorizeAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        context.Response.Headers.CacheControl = "no-store";

        return await mediator.Send(
            new AuthorizeTrackerConnectionCommand(p, RouteProvider(context)),
            cancellationToken).ConfigureAwait(false);
    }

    // Reads and consumes the state-bound consent in short units outside one transaction, so the callback cannot be
    // one mediator message (see TrackerCallbackService); the architecture scan names it as the one such delegate.
    private static async Task<Result> CallbackAsync(
        HttpContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        // Without a resolved tenant the guard throws before anything is read or consumed; the tenant filter turns
        // that refusal into the one generic browser page for a browser navigation.
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        context.Response.Headers.CacheControl = "no-store";

        var query = context.Request.Query;
        var callback = context.RequestServices.GetRequiredService<TrackerCallbackService>();
        var outcome = await callback.CompleteAsync(RouteProvider(context), query["code"], query["state"], query["error"], cancellationToken).ConfigureAwait(false);

        return CallbackAnswer(context, outcome);
    }

    private static string RouteProvider(HttpContext context) => context.Request.RouteValues["provider"] as string ?? string.Empty;

    private static async Task<Result<TrackerConnectionListResponse>> ListAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        return await mediator.Send(new ListTrackerConnectionsQuery(p), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result> DisconnectAsync(
        Guid p,
        Guid c,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        return await mediator.Send(
            new DisconnectTrackerConnectionCommand(p, c, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<TrackerResourceResponse>> ResourcesAsync(
        Guid p,
        Guid c,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        context.Response.Headers.CacheControl = "no-store";

        return await context.RequestServices.GetRequiredService<TrackerImportService>()
            .ListResourcesAsync(p, c, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<TrackerImportPreviewResponse>> PreviewImportAsync(
        Guid p,
        Guid c,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        context.Response.Headers.CacheControl = "no-store";

        var (body, error) = await ReadImportBodyAsync(context, cancellationToken).ConfigureAwait(false);

        return error is not null
            ? Result.Failure<TrackerImportPreviewResponse>(error)
            : await context.RequestServices.GetRequiredService<TrackerImportService>()
                .PreviewAsync(p, c, body, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<TrackerSyncStatusDto>> SyncAsync(
        Guid p,
        Guid c,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        context.Response.Headers.CacheControl = "no-store";

        return await mediator.Send(
            new RequestTrackerSyncCommand(p, c, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<TrackerSyncStatusDto>> SyncStatusAsync(
        Guid p,
        Guid c,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        context.Response.Headers.CacheControl = "no-store";

        return await mediator.Send(new GetTrackerSyncStatusQuery(p, c), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<TrackerImportResponse>> ImportAsync(
        Guid p,
        Guid c,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        context.Response.Headers.CacheControl = "no-store";

        var (body, error) = await ReadImportBodyAsync(context, cancellationToken).ConfigureAwait(false);

        return error is not null
            ? Result.Failure<TrackerImportResponse>(error)
            : await context.RequestServices.GetRequiredService<TrackerImportService>()
                .ImportAsync(p, c, body, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(System.Text.Json.JsonElement Body, Error? Error)> ReadImportBodyAsync(
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var read = await AuthoringEndpointSupport.ReadBodyAsync(context, 4096, cancellationToken).ConfigureAwait(false);

        return read.Error is not null
            ? read
            : (read.Body, AuthoringEndpointSupport.UnknownMembers(read.Body, TrackerImportInput.Members, "tracker import"));
    }
}
