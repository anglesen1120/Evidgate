using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Application.Queries;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Authoring.Endpoints;

/// <summary>
/// The generation routes under <c>/v1/projects/{p}/authoring/generations</c>: create, estimate, list, detail, cancel and accept.
/// Delegates only bind the route, query and body and answer in <see cref="Result"/> terms; the pipeline decides the
/// permission and the tenant, and the host filter renders the envelope.
/// </summary>
internal static class AuthoringGenerationEndpoints
{
    /// <summary>Maps the generation routes onto the authoring group.</summary>
    /// <param name="authoring">The <c>/v1/projects/{p}/authoring</c> group the host already created.</param>
    internal static void MapAuthoringGenerationEndpoints(RouteGroupBuilder authoring)
    {
        ArgumentNullException.ThrowIfNull(authoring);

        authoring.MapGet("/generations", ListAsync)
            .Produces<GenerationListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Keyset page of a project's generations, newest first");

        // The bodiless `.Produces(200)` keeps the `Result<T>` wrapper out of the served OpenAPI document.
        authoring.MapPost("/generations", CreateAsync)
            .WithJsonBodyLimit()
            .Accepts<CreateGenerationRequest>("application/json")
            .Produces<GenerationCreateResponse>(StatusCodes.Status202Accepted)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .Produces(StatusCodes.Status429TooManyRequests)
            .Produces(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Queue a checklist or test case generation");

        authoring.MapPost("/generations/estimate", EstimateAsync)
            .WithJsonBodyLimit()
            .Accepts<CreateGenerationRequest>("application/json")
            .Produces<GenerationEstimateResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .Produces(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("What a create with the same body would cost, without queueing anything");

        authoring.MapGet("/generations/{g}", GetAsync)
            .DenyApiToken()
            .Produces<GenerationDetailDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .WithSummary("One generation with its progress, provenance and draft references");

        authoring.MapPost("/generations/{g}/cancel", CancelAsync)
            .WithJsonBodyLimit()
            .Produces<CancelGenerationResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Cancel a queued or running generation; a terminal one answers changed false");

        authoring.MapPost("/generations/{g}/accept", AcceptAsync)
            .WithJsonBodyLimit()
            .Produces<AcceptGenerationResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status412PreconditionFailed)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Accept draft references of a succeeded generation and publish them");
    }

    private static async Task<Result<GenerationListResponse>> ListAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var query = context.Request.Query;
        // Generation pages are smaller than the authoring default: 20 rows, at most 100.
        var requestError = AuthoringEndpointSupport.LimitError(query["limit"], out var limit, defaultLimit: 20, maxLimit: 100);

        var action = AuthoringEndpointSupport.Blank(query["action"]);
        if (requestError is null && action is not null && !GenerationVocabulary.Actions.Contains(action, StringComparer.Ordinal))
        {
            requestError = AuthoringErrors.Invalid("/action", "invalid", "the action is not one this list knows");
        }

        var state = AuthoringEndpointSupport.Blank(query["state"]);
        if (requestError is null && state is not null && !GenerationVocabulary.States.Contains(state, StringComparer.Ordinal))
        {
            requestError = AuthoringErrors.Invalid("/state", "invalid", "the state is not one this list knows");
        }

        DateTimeOffset? from = null;
        DateTimeOffset? to = null;
        requestError ??= AuthoringVersionInstant.Read(AuthoringEndpointSupport.Blank(query["from"]), "/from", out from);
        requestError ??= AuthoringVersionInstant.Read(AuthoringEndpointSupport.Blank(query["to"]), "/to", out to);

        return await mediator.Send(
            new ListGenerationsQuery(
                p,
                action,
                state,
                from,
                to,
                AuthoringEndpointSupport.Blank(query["cursor"]),
                limit,
                requestError),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<GenerationCreateResponse>> CreateAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, readError) = await AuthoringEndpointSupport
            .ReadBodyAsync(context, AuthoringGenerationPayload.BodyCap, cancellationToken)
            .ConfigureAwait(false);
        var command = AuthoringGenerationPayload.Read(
            p,
            body,
            readError,
            AuthoringEndpointSupport.IdempotencyKey(context));

        return await mediator.Send(command, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<GenerationEstimateResponse>> EstimateAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, readError) = await AuthoringEndpointSupport
            .ReadBodyAsync(context, AuthoringGenerationPayload.BodyCap, cancellationToken)
            .ConfigureAwait(false);
        var command = AuthoringGenerationPayload.Read(p, body, readError, idempotencyKey: string.Empty);

        return await mediator
            .Send(new EstimateGenerationQuery(command.Ask, command.RequestError), cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<Result<GenerationDetailDto>> GetAsync(
        Guid p,
        Guid g,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var result = await mediator.Send(new GetGenerationQuery(p, g), cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            AuthoringEndpointSupport.SetVersionETag(context, result.Value.Version);
        }

        return result;
    }

    private static async Task<Result<CancelGenerationResponse>> CancelAsync(
        Guid p,
        Guid g,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, bodyError) = await AuthoringEndpointSupport.ReadOptionalBodyAsync(context, cancellationToken).ConfigureAwait(false);
        if (bodyError is not null)
        {
            return Result.Failure<CancelGenerationResponse>(bodyError);
        }

        if (body.ValueKind == JsonValueKind.Object
            && AuthoringEndpointSupport.UnknownMembers(body, [], "cancel request") is { } unknown)
        {
            return Result.Failure<CancelGenerationResponse>(unknown);
        }

        return await mediator.Send(
            new CancelGenerationCommand(p, g, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<AcceptGenerationResponse>> AcceptAsync(
        Guid p,
        Guid g,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        if (AuthoringEndpointSupport.IfMatchVersion(context, out var expectedVersion) is { } precondition)
        {
            return Result.Failure<AcceptGenerationResponse>(precondition);
        }

        var (body, bodyError) = await AuthoringEndpointSupport
            .ReadBodyAsync(context, AuthoringGenerationPayload.BodyCap, cancellationToken)
            .ConfigureAwait(false);
        if (bodyError is not null)
        {
            return Result.Failure<AcceptGenerationResponse>(bodyError);
        }

        // A misspelled member must not publish: the versions an accept writes cannot be amended.
        if (UnknownAcceptMember(body) is { } unknown)
        {
            return Result.Failure<AcceptGenerationResponse>(unknown);
        }

        return await mediator.Send(
            new AcceptGenerationCommand(p, g, expectedVersion, body, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static Error? UnknownAcceptMember(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (AuthoringEndpointSupport.UnknownMembers(body, ["refs", "reason"], "accept request") is { } root)
        {
            return root;
        }

        if (!body.TryGetProperty("refs", out var refs) || refs.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var index = 0;
        foreach (var reference in refs.EnumerateArray())
        {
            if (reference.ValueKind == JsonValueKind.Object
                && AuthoringEndpointSupport.UnknownMembers(
                    reference,
                    ["entity_kind", "entity_id", "version_no"],
                    "accept reference",
                    string.Create(CultureInfo.InvariantCulture, $"/refs/{index}/")) is { } nested)
            {
                return nested;
            }

            index++;
        }

        return null;
    }
}
