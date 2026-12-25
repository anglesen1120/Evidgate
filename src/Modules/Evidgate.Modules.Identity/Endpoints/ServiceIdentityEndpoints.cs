using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Identity.Application.Commands;
using Evidgate.Modules.Identity.Application.Queries;
using Evidgate.Modules.Identity.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Endpoints;

/// <summary>
/// The service-identity routes: <c>POST/GET /v1/orgs/{o}/service-identities</c>,
/// <c>DELETE /v1/service-identities/{s}</c> and <c>POST /v1/service-identities/{s}/rotate</c>. Create and
/// rotate answer a private key exactly once, so both are uncacheable.
/// </summary>
public static class ServiceIdentityEndpoints
{
    /// <summary>A name, an id and a timestamp: far above any legal create and bounded before parsing.</summary>
    private const int MaxBodyBytes = 4096;

    /// <summary>Maps the routes and returns the group so the host applies its filters.</summary>
    /// <param name="routes">The route builder.</param>
    public static RouteGroupBuilder MapServiceIdentityEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/v1").WithTags("identity");

        group.MapPost("/orgs/{o}/service-identities", CreateAsync)
            .WithJsonBodyLimit()
            .Accepts<CreateServiceIdentityRequest>("application/json")
            .Produces<ServiceIdentityCreatedResponse>(StatusCodes.Status200OK)
            .WithSummary("Create an agent identity; its enrolment bundle is returned once");
        group.MapGet("/orgs/{o}/service-identities", ListAsync)
            .Produces<ServiceIdentityListResponse>(StatusCodes.Status200OK)
            .WithSummary("Cursor page of an organization's agent identities, no key material");
        group.MapDelete("/service-identities/{s}", RevokeAsync)
            .WithoutRequestBody()
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status200OK)
            .WithSummary("Revoke an agent identity immediately and finally");
        group.MapPost("/service-identities/{s}/rotate", RotateAsync)
            .WithJsonBodyLimit()
            .Accepts<RotateServiceIdentityRequest>("application/json")
            .Produces<RotatedServiceIdentityResponse>(StatusCodes.Status200OK)
            .WithSummary("Rotate an agent identity's key; its enrolment bundle is returned once");

        return group;
    }

    private static async Task<Result<ServiceIdentityCreatedResponse>> CreateAsync(
        Guid o,
        HttpContext context,
        IMediator mediator,
        IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";

        var (body, bodyError) = await BoundedJsonBody
            .ReadAsync(context, MaxBodyBytes, cancellationToken)
            .ConfigureAwait(false);

        using (body)
        {
            if (body is null)
            {
                return Result.Failure<ServiceIdentityCreatedResponse>(bodyError!);
            }

            if (body.RootElement.ValueKind is not JsonValueKind.Object
                || UnstorableJsonText.HasUnstorableText(body.RootElement))
            {
                return Result.Failure<ServiceIdentityCreatedResponse>(
                    BoundedJsonBody.Invalid("the request body must be a JSON object of storable text"));
            }

            CreateServiceIdentityRequest request;
            try
            {
                request = body.RootElement.Deserialize<CreateServiceIdentityRequest>(json.Value.SerializerOptions)
                    ?? new CreateServiceIdentityRequest(string.Empty, null, null);
            }
            catch (JsonException exception)
            {
                return Result.Failure<ServiceIdentityCreatedResponse>(Error.Invalid(
                    "the body does not match the service identity shape",
                    [new ErrorDetail(exception.Path ?? string.Empty, "invalid")]));
            }

            return await mediator.Send(
                new CreateServiceIdentityCommand(o, request.Name, request.PoolId, request.ExpiresAt),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<Result<ServiceIdentityListResponse>> ListAsync(
        Guid o,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (EdgeInputs.LimitError(context.Request.Query["limit"], out var limit) is { } error)
        {
            return Result.Failure<ServiceIdentityListResponse>(error);
        }

        return await mediator.Send(
            new ListServiceIdentitiesQuery(o, EdgeInputs.Cursor(context), limit),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result> RevokeAsync(
        Guid s,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.Send(new RevokeServiceIdentityCommand(s), cancellationToken).ConfigureAwait(false);

    private static async Task<Result<RotatedServiceIdentityResponse>> RotateAsync(
        Guid s,
        HttpContext context,
        IMediator mediator,
        IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";

        var (body, bodyError) = await BoundedJsonBody
            .ReadAsync(context, MaxBodyBytes, cancellationToken)
            .ConfigureAwait(false);

        using (body)
        {
            if (body is null)
            {
                return Result.Failure<RotatedServiceIdentityResponse>(bodyError!);
            }

            if (body.RootElement.ValueKind is not JsonValueKind.Object
                || UnstorableJsonText.HasUnstorableText(body.RootElement))
            {
                return Result.Failure<RotatedServiceIdentityResponse>(
                    BoundedJsonBody.Invalid("the request body must be a JSON object of storable text"));
            }

            RotateServiceIdentityRequest request;
            try
            {
                request = body.RootElement.Deserialize<RotateServiceIdentityRequest>(json.Value.SerializerOptions)
                    ?? new RotateServiceIdentityRequest(null);
            }
            catch (JsonException exception)
            {
                return Result.Failure<RotatedServiceIdentityResponse>(Error.Invalid(
                    "the body does not match the service identity rotation shape",
                    [new ErrorDetail(exception.Path ?? string.Empty, "invalid")]));
            }

            var result = await mediator.Send(
                new RotateServiceIdentityCommand(s, request.OverlapMinutes, EdgeInputs.IdempotencyKey(context)),
                cancellationToken).ConfigureAwait(false);

            return result.IsSuccess
                ? Result.Success(ToResponse(result.Value), result.Status)
                : Result.Failure<RotatedServiceIdentityResponse>(result.Error!);
        }
    }

    private static RotatedServiceIdentityResponse ToResponse(RotatedServiceIdentityResult value) => new(
        value.Id,
        value.Name,
        value.PoolId,
        value.ExpiresAt,
        value.RotatedFromId,
        value.RotationEndsAt,
        value.Bundle);
}
