using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Queries;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Modules.Authoring.Endpoints;

/// <summary>
/// The report share routes of the authoring group: issue, list and revoke. Delegates only bind and answer in
/// <see cref="Result"/> terms; the anonymous public read lives at the host edge beside the other pre-tenant routes.
/// </summary>
internal static class AuthoringReportShareEndpoints
{
    /// <summary>The body cap of the issue route: one integer member fits with room to spare.</summary>
    internal const int ShareBodyCap = 4 * 1024;

    private static readonly string[] ShareWriteMembers = ["expires_in_days"];

    /// <summary>Maps the issue, list and revoke routes onto the authoring group.</summary>
    /// <param name="authoring">The <c>/v1/projects/{p}/authoring</c> group the host already created.</param>
    internal static void MapAuthoringReportShareEndpoints(RouteGroupBuilder authoring)
    {
        ArgumentNullException.ThrowIfNull(authoring);

        authoring.MapPost("/reports/{r}/shares", IssueAsync)
            .WithJsonBodyLimit()
            .Accepts<CreateTestReportShareRequest>("application/json")
            .Produces<TestReportShareCreatedDto>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .Produces(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Issue a read-only share link for one report; the token is returned once");

        authoring.MapGet("/reports/{r}/shares", ListAsync)
            .Produces<TestReportShareListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Cursor page of one report's share links, metadata only");

        authoring.MapDelete("/reports/{r}/shares/{s}", RevokeAsync)
            .WithoutRequestBody()
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .WithSummary("Revoke one share link");
    }

    private static async Task<Result<TestReportShareCreatedDto>> IssueAsync(
        Guid p,
        Guid r,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        // The response carries the token once, so it is never cached.
        context.Response.Headers[HeaderNames.CacheControl] = "no-store";

        var (body, bodyError) = await AuthoringEndpointSupport
            .ReadBodyAsync(context, ShareBodyCap, cancellationToken)
            .ConfigureAwait(false);
        if (bodyError is not null)
        {
            return Result.Failure<TestReportShareCreatedDto>(bodyError);
        }

        if (AuthoringEndpointSupport.UnknownMembers(body, ShareWriteMembers, "report share") is { } unknown)
        {
            return Result.Failure<TestReportShareCreatedDto>(unknown);
        }

        if (ExpiresInDaysError(body, out var days) is { } invalid)
        {
            return Result.Failure<TestReportShareCreatedDto>(invalid);
        }

        return await mediator.Send(new CreateTestReportShareCommand(p, r, days), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<TestReportShareListResponse>> ListAsync(
        Guid p,
        Guid r,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var requestError = AuthoringEndpointSupport.LimitError(context.Request.Query["limit"], out var limit);

        // The pipeline authorizes the caller before the handler answers the query error.
        return await mediator.Send(
            new ListTestReportSharesQuery(
                p,
                r,
                AuthoringEndpointText.Blank(context.Request.Query["cursor"]),
                limit,
                requestError),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result> RevokeAsync(
        Guid p,
        Guid r,
        Guid s,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        return await mediator.Send(new RevokeTestReportShareCommand(p, r, s), cancellationToken).ConfigureAwait(false);
    }

    private static Error? ExpiresInDaysError(JsonElement body, out int? days)
    {
        days = null;

        if (!body.TryGetProperty("expires_in_days", out var member) || member.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (member.ValueKind != JsonValueKind.Number || !member.TryGetInt32(out var parsed))
        {
            return AuthoringErrors.Invalid(
                "/expires_in_days",
                "invalid",
                "expires_in_days must be an integer between 1 and 90");
        }

        if (parsed is < 1 or > CreateTestReportShareCommandHandler.MaxExpiresInDays)
        {
            return AuthoringErrors.Invalid(
                "/expires_in_days",
                "out_of_range",
                "expires_in_days must be between 1 and 90");
        }

        days = parsed;

        return null;
    }
}
