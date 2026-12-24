using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.ManualRuns;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Authoring.Endpoints;

/// <summary>
/// The create and read routes of the manual runs: the project's run list and create
/// (<c>/v1/projects/{p}/manual-runs</c>) and one run with its cases (<c>/v1/manual-runs/{r}</c>). Delegates only
/// bind the route and the body: authorization is the pipeline, the tenant is the request's, and the envelope is the
/// host's filter.
/// </summary>
internal static class ManualRunCreateReadEndpoints
{
    /// <summary>The body cap of the create route: the authoring route-body rule of 64 KiB.</summary>
    internal const int WriteBodyCap = 64 * 1024;

    /// <summary>Maps the manual run create and read routes onto the module's <c>/v1</c> group.</summary>
    /// <param name="v1">The <c>/v1</c> group the host already created.</param>
    internal static void MapManualRunCreateReadEndpoints(RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);

        v1.MapGet("/projects/{p}/manual-runs", ListAsync)
            .Produces<ManualRunListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Keyset page of a project's manual test runs, newest first");

        v1.MapPost("/projects/{p}/manual-runs", CreateAsync)
            .WithJsonBodyLimit()
            .Accepts<CreateManualRunRequest>("application/json")
            .Produces<ManualRunCreatedDto>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .Produces(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Start a manual test run from a selection of cases, pinning each case's current version");

        v1.MapGet("/manual-runs/{r}", GetAsync)
            .Produces<ManualRunDetailDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("One manual test run with a page of its pinned cases and each case's latest result");

        v1.MapGet("/manual-runs/{r}/summary", GetSummaryAsync)
            .Produces<ManualRunOutcomeSummaryDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Outcome counts of one manual run, in total and per feature and requirement");
    }

    private static async Task<Result<ManualRunListResponse>> ListAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var requestError = AuthoringEndpointSupport.LimitError(context.Request.Query["limit"], out var limit);

        // The pipeline authorizes the caller before the handler answers the query error.
        return await mediator.Send(
            new ListManualRunsQuery(p, AuthoringEndpointSupport.Blank(context.Request.Query["cursor"]), limit, requestError),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<ManualRunOutcomeSummaryDto>> GetSummaryAsync(
        Guid r,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        return await mediator.Send(new GetManualRunSummaryQuery(r), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<ManualRunDetailDto>> GetAsync(
        Guid r,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var requestError = AuthoringEndpointSupport.LimitError(context.Request.Query["limit"], out var limit);

        return await mediator.Send(
            new GetManualRunQuery(r, AuthoringEndpointSupport.Blank(context.Request.Query["cursor"]), limit, requestError),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<ManualRunCreatedDto>> CreateAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Refuse an unresolved caller before anything else reads the request.
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, bodyError) = await AuthoringEndpointSupport.ReadBodyAsync(context, WriteBodyCap, cancellationToken).ConfigureAwait(false);
        if (bodyError is not null)
        {
            return Result.Failure<ManualRunCreatedDto>(bodyError);
        }

        if (AuthoringEndpointSupport.UnknownMembers(body, ManualRunBody.WriteMembers, "manual run") is { } unknown)
        {
            return Result.Failure<ManualRunCreatedDto>(unknown);
        }

        return await mediator.Send(
            new CreateManualRunCommand(p, body, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }
}
