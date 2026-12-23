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
/// The manual run result and release-bind routes (<c>/v1/manual-runs/{r}/results</c> and
/// <c>/v1/manual-runs/{r}/release</c>). Delegates only bind the route and the strict body and answer in
/// <see cref="Result"/> terms: permissions, locks, transactions and idempotency stay in the C2 pipeline.
/// </summary>
internal static class ManualRunResultEndpoints
{
    /// <summary>Maps the two write routes onto the module's <c>/v1</c> group.</summary>
    /// <param name="v1">The <c>/v1</c> group the host already created.</param>
    internal static void MapManualRunResultEndpoints(RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);

        // The bodiless `.Produces(200)` keeps the C8 `Result<T>` wrapper out of the served OpenAPI document.
        v1.MapPost("/manual-runs/{r}/results", AppendResultAsync)
            .WithJsonBodyLimit()
            .Accepts<RecordManualResultRequest>("application/json")
            .Produces<ManualResultDto>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .Produces(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Append one result to a pinned case of an open manual run");

        v1.MapPost("/manual-runs/{r}/release", BindReleaseAsync)
            .WithJsonBodyLimit()
            .Accepts<BindManualRunReleaseRequest>("application/json")
            .Produces<ManualRunReleaseDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .Produces(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Bind an open manual run to an active release of its project");
    }

    private static async Task<Result<ManualResultDto>> AppendResultAsync(
        Guid r,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, bodyError) = await AuthoringEndpointSupport
            .ReadBodyAsync(context, cancellationToken)
            .ConfigureAwait(false);
        if (bodyError is not null)
        {
            return Result.Failure<ManualResultDto>(bodyError);
        }

        // Artifact references and every other undeclared member are refused here, before any command runs.
        if (AuthoringEndpointSupport.UnknownMembers(body, ManualResultBody.ResultMembers, "manual result") is { } unknown)
        {
            return Result.Failure<ManualResultDto>(unknown);
        }

        return await mediator.Send(
            new RecordManualResultCommand(r, body, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<ManualRunReleaseDto>> BindReleaseAsync(
        Guid r,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, bodyError) = await AuthoringEndpointSupport
            .ReadBodyAsync(context, cancellationToken)
            .ConfigureAwait(false);
        if (bodyError is not null)
        {
            return Result.Failure<ManualRunReleaseDto>(bodyError);
        }

        if (AuthoringEndpointSupport.UnknownMembers(body, ManualResultBody.ReleaseMembers, "manual run release") is { } unknown)
        {
            return Result.Failure<ManualRunReleaseDto>(unknown);
        }

        return await mediator.Send(
            new BindManualRunReleaseCommand(r, body, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }
}
