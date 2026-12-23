using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Application.Queries;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Authoring.Endpoints;

/// <summary>The link and coverage routes of a requirement; the route group and the shared helpers are in the other part.</summary>
internal static partial class AuthoringRequirementEndpoints
{
    private static readonly string[] LinkMembers = ["checklist_item_id", "manual_test_case_id", "expected_version_id"];
    private static readonly string[] RelinkMembers = ["pinned_version_id", "expected_version_id"];
    private static readonly string[] DismissMembers = ["pinned_version_id", "expected_version_id", "reason"];

    private static void MapRequirementLinkEndpoints(RouteGroupBuilder authoring)
    {
        authoring.MapGet("/requirements/{r}/coverage", GetCoverageAsync)
            .Produces<RequirementCoverageResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("The cases a requirement reaches, its pinned targets and stale counts, one keyset page of cases");

        // The bodiless `.Produces(200)` keeps the C8 `Result<T>` wrapper out of the served OpenAPI document.
        authoring.MapPost("/requirements/{r}/links", CreateLinkAsync)
            .WithJsonBodyLimit()
            .Accepts<CreateRequirementLinkRequest>("application/json")
            .Produces<RequirementLinkResponse>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status412PreconditionFailed)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .Produces(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Pin one checklist item or manual case to the head version of a requirement");

        authoring.MapDelete("/requirements/{r}/links/{l}", DeleteLinkAsync)
            .WithoutRequestBody()
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Remove one link of a requirement");

        authoring.MapPost("/requirements/{r}/links/{l}/relink", RelinkLinkAsync)
            .WithJsonBodyLimit()
            .Accepts<RelinkRequirementLinkRequest>("application/json")
            .Produces<RequirementLinkResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status412PreconditionFailed)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .Produces(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Move a stale link to the current head version of its requirement");

        authoring.MapPost("/requirements/{r}/links/{l}/dismiss", DismissLinkAsync)
            .WithJsonBodyLimit()
            .Accepts<DismissRequirementLinkRequest>("application/json")
            .Produces<RequirementLinkReviewResponse>(StatusCodes.Status201Created)
            .Produces<RequirementLinkReviewResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status412PreconditionFailed)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .Produces(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Record that a stale link was reviewed against the current head version");
    }

    private static async Task<Result<RequirementCoverageResponse>> GetCoverageAsync(
        Guid p,
        Guid r,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var requestError = AuthoringEndpointSupport.LimitError(context.Request.Query["limit"], out var limit);
        var afterCode = AuthoringEndpointText.Blank(context.Request.Query["after_code"]);
        if (requestError is null && afterCode is not null && !AuthoringCode.IsWellFormed(afterCode))
        {
            requestError = AuthoringErrors.Invalid("/after_code", "invalid", "after_code is not a case code this list issued");
        }

        // The pipeline authorizes the caller before the handler answers the query error.
        return await mediator.Send(
            new GetRequirementCoverageQuery(p, r, afterCode, limit, requestError),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<RequirementLinkResponse>> CreateLinkAsync(
        Guid p,
        Guid r,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, bodyError) = await AuthoringEndpointSupport.ReadBodyAsync(context, cancellationToken).ConfigureAwait(false);
        if (bodyError is not null)
        {
            return Result.Failure<RequirementLinkResponse>(bodyError);
        }

        if (AuthoringEndpointSupport.UnknownMembers(body, LinkMembers, "requirement link") is { } unknown)
        {
            return Result.Failure<RequirementLinkResponse>(unknown);
        }

        var itemError = ReadId(body, "checklist_item_id", out var item);
        var manualError = ReadId(body, "manual_test_case_id", out var manual);
        var expectedError = ReadId(body, "expected_version_id", out var expected);
        var idError = itemError ?? manualError ?? expectedError;
        if (idError is not null)
        {
            return Result.Failure<RequirementLinkResponse>(idError);
        }

        return await mediator.Send(
            new LinkRequirementCommand(p, r, item, manual, expected, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result> DeleteLinkAsync(
        Guid p,
        Guid r,
        Guid l,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        return await mediator.Send(
            new UnlinkRequirementCommand(p, r, l, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<RequirementLinkResponse>> RelinkLinkAsync(
        Guid p,
        Guid r,
        Guid l,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var review = await ReadReviewBodyAsync(context, RelinkMembers, "requirement relink", cancellationToken).ConfigureAwait(false);
        if (review.Error is not null)
        {
            return Result.Failure<RequirementLinkResponse>(review.Error);
        }

        return await mediator.Send(
            new RelinkRequirementCommand(p, r, l, review.Pinned, review.Expected, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<RequirementLinkReviewResponse>> DismissLinkAsync(
        Guid p,
        Guid r,
        Guid l,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var review = await ReadReviewBodyAsync(context, DismissMembers, "requirement link review", cancellationToken).ConfigureAwait(false);
        if (review.Error is not null)
        {
            return Result.Failure<RequirementLinkReviewResponse>(review.Error);
        }

        string? reason = null;
        if (review.Body.TryGetProperty("reason", out var reasonElement) && reasonElement.ValueKind != JsonValueKind.Null)
        {
            if (reasonElement.ValueKind != JsonValueKind.String)
            {
                return Result.Failure<RequirementLinkReviewResponse>(AuthoringErrors.Invalid("/reason", "invalid_text", "the reason must be a string"));
            }

            reason = reasonElement.GetString();
        }

        return await mediator.Send(
            new DismissRequirementCommand(p, r, l, review.Pinned, review.Expected, reason, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The closed body both review routes share: the pin and the head the caller read, both required.</summary>
    private static async Task<(JsonElement Body, Guid Pinned, Guid Expected, Error? Error)> ReadReviewBodyAsync(
        HttpContext context,
        string[] members,
        string what,
        CancellationToken cancellationToken)
    {
        var (body, bodyError) = await AuthoringEndpointSupport.ReadBodyAsync(context, cancellationToken).ConfigureAwait(false);
        if (bodyError is not null)
        {
            return (body, default, default, bodyError);
        }

        if (AuthoringEndpointSupport.UnknownMembers(body, members, what) is { } unknown)
        {
            return (body, default, default, unknown);
        }

        var pinnedError = ReadRequiredId(body, "pinned_version_id", out var pinned);
        var expectedError = ReadRequiredId(body, "expected_version_id", out var expected);

        return (body, pinned, expected, pinnedError ?? expectedError);
    }

    private static Error? ReadRequiredId(JsonElement body, string member, out Guid value)
    {
        value = default;
        var error = ReadId(body, member, out var id);
        if (error is not null)
        {
            return error;
        }

        if (id is not { } parsed)
        {
            return AuthoringErrors.Invalid("/" + member, "required", member + " is required");
        }

        value = parsed;
        return null;
    }

    /// <summary>Reads an optional uuid member: absent or <c>null</c> is no value, anything else must be a non-empty uuid string.</summary>
    private static Error? ReadId(JsonElement body, string member, out Guid? value)
    {
        value = null;
        if (!body.TryGetProperty(member, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.String && AuthoringEndpointSupport.TryParseGuid(element.GetString(), out var id) && id != Guid.Empty)
        {
            value = id;

            return null;
        }

        return AuthoringErrors.Invalid("/" + member, "invalid", member + " must be a uuid");
    }
}
