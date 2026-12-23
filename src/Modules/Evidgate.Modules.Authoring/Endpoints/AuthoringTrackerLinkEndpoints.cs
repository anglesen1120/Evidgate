using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Queries;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Trackers.Application;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Authoring.Endpoints;

/// <summary>
/// The bug list and bug-link routes. Delegates only bind, send one message and map the <see cref="Result"/>:
/// authorization is each handler's <c>[Permission]</c>, the tenant is the pipeline's, and issue titles are untrusted
/// tracker text.
/// </summary>
internal static class AuthoringTrackerLinkEndpoints
{
    private const int MaximumQueryLength = 200;

    private static readonly string[] LinkMembers = ["tracker_item_id", "manual_test_case_id", "test_case_id"];

    internal static void MapAuthoringTrackerLinkEndpoints(RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);

        v1.MapGet("/projects/{p}/tracker-bugs", ListBugsAsync)
            .Produces<TrackerBugListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Keyset page of a project's live bug items, oldest first; no provider call");

        v1.MapGet("/projects/{p}/tracker-item-links", ListLinksAsync)
            .Produces<TrackerItemLinkListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Open bugs linked to one manual or automated test case");

        // The bodiless `.Produces(200)` keeps the C8 `Result<T>` wrapper out of the served OpenAPI document.
        v1.MapPost("/projects/{p}/tracker-item-links", CreateLinkAsync)
            .WithJsonBodyLimit()
            .Accepts<CreateTrackerItemLinkRequest>("application/json")
            .Produces<CreateTrackerItemLinkResponse>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Link one bug item to exactly one manual or automated test case");

        v1.MapDelete("/projects/{p}/tracker-item-links/{l}", DeleteLinkAsync)
            .WithoutRequestBody()
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status200OK)
            .WithSummary("Remove one bug link; the item and the case are untouched");
    }

    private static async Task<Result<TrackerBugListResponse>> ListBugsAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var requestError = AuthoringEndpointSupport.LimitError(context.Request.Query["limit"], out var limit);
        var query = AuthoringEndpointText.Blank(context.Request.Query["q"]);
        if (query is not null && requestError is null)
        {
            // PostgreSQL text refuses NUL after the statement starts, and stored titles are NFC.
            if (AuthoringText.ContainsNul(query))
            {
                requestError = AuthoringErrors.Invalid("/q", "invalid_text", "q must not contain a NUL (U+0000) character");
            }
            else if (!AuthoringText.Fits(query = AuthoringText.Normalize(query), MaximumQueryLength))
            {
                requestError = AuthoringErrors.Invalid("/q", "too_long", "q is at most 200 characters");
            }
        }

        return await mediator.Send(
            new ListTrackerBugsQuery(
                p,
                query,
                AuthoringEndpointText.Blank(context.Request.Query["cursor"]),
                limit,
                requestError),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<TrackerItemLinkListResponse>> ListLinksAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var manualError = ReadQueryId(context.Request.Query["manual_test_case_id"], "manual_test_case_id", out var manual);
        var caseError = ReadQueryId(context.Request.Query["test_case_id"], "test_case_id", out var testCase);

        return await mediator.Send(
            new ListTrackerItemLinksQuery(p, manual, testCase, manualError ?? caseError),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<CreateTrackerItemLinkResponse>> CreateLinkAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, bodyError) = await AuthoringEndpointSupport.ReadBodyAsync(context, cancellationToken).ConfigureAwait(false);
        if (bodyError is not null)
        {
            return Result.Failure<CreateTrackerItemLinkResponse>(bodyError);
        }

        if (AuthoringEndpointSupport.UnknownMembers(body, LinkMembers, "tracker item link") is { } unknown)
        {
            return Result.Failure<CreateTrackerItemLinkResponse>(unknown);
        }

        var bugError = ReadId(body, "tracker_item_id", out var bug, required: true);
        var manualError = ReadId(body, "manual_test_case_id", out var manual, required: false);
        var caseError = ReadId(body, "test_case_id", out var testCase, required: false);
        var idError = bugError ?? manualError ?? caseError;
        if (idError is not null)
        {
            return Result.Failure<CreateTrackerItemLinkResponse>(idError);
        }

        return await mediator.Send(
            new CreateTrackerItemLinkCommand(p, bug!.Value, manual, testCase, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result> DeleteLinkAsync(
        Guid p,
        Guid l,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        return await mediator.Send(
            new DeleteTrackerItemLinkCommand(p, l, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static Error? ReadId(JsonElement body, string member, out Guid? value, bool required)
    {
        value = null;
        if (!body.TryGetProperty(member, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return required
                ? AuthoringErrors.Invalid("/" + member, "required", member + " is required")
                : null;
        }

        if (element.ValueKind == JsonValueKind.String
            && AuthoringEndpointSupport.TryParseGuid(element.GetString(), out var id)
            && id != Guid.Empty)
        {
            value = id;
            return null;
        }

        return AuthoringErrors.Invalid("/" + member, "invalid", member + " must be a uuid");
    }

    private static Error? ReadQueryId(string? raw, string member, out Guid? value)
    {
        value = null;
        if (AuthoringEndpointText.Blank(raw) is not { } text)
        {
            return null;
        }

        if (AuthoringEndpointSupport.TryParseGuid(text, out var id) && id != Guid.Empty)
        {
            value = id;
            return null;
        }

        return AuthoringErrors.Invalid("/" + member, "invalid", member + " must be a uuid");
    }
}
