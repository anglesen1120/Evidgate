using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.ManualRuns;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Authoring.Endpoints;

/// <summary>
/// The manual run close route (<c>POST /v1/manual-runs/{r}/close</c>). The command carries no body; a non-empty JSON
/// object is refused as an unknown member so a caller cannot believe it named options the close does not take.
/// </summary>
internal static class ManualRunCloseEndpoints
{
    /// <summary>Maps the close route onto the module's <c>/v1</c> group.</summary>
    /// <param name="v1">The <c>/v1</c> group the host already created.</param>
    internal static void MapManualRunCloseEndpoints(RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);

        v1.MapPost("/manual-runs/{r}/close", CloseAsync)
            .WithJsonBodyLimit()
            .Produces<ManualRunCloseDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .Produces(StatusCodes.Status429TooManyRequests)
            .Produces(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Close an open manual run into an immutable evidence revision; a closed run answers its receipt");
    }

    private static async Task<Result<ManualRunCloseDto>> CloseAsync(
        Guid r,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, bodyError) = await AuthoringEndpointSupport
            .ReadOptionalBodyAsync(context, cancellationToken)
            .ConfigureAwait(false);
        if (bodyError is not null)
        {
            return Result.Failure<ManualRunCloseDto>(bodyError);
        }

        if (body.ValueKind != JsonValueKind.Undefined
            && AuthoringEndpointSupport.UnknownMembers(body, [], "manual run close") is { } unknown)
        {
            return Result.Failure<ManualRunCloseDto>(unknown);
        }

        return await mediator.Send(
            new CloseManualRunCommand(r, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }
}
