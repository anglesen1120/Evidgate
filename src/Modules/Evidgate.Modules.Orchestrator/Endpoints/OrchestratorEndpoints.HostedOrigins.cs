using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Application.HostedOrigins;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Orchestrator.Endpoints;

/// <summary>The hosted-origin routes: the staging sites a project declares for the hosted runner.</summary>
public static partial class OrchestratorEndpoints
{
    /// <summary>The contract body's <c>x-max-bytes</c>, read before the handler's schema check.</summary>
    internal const int MaxHostedOriginBytes = 2048;

    private static void MapHostedOrigins(RouteGroupBuilder group)
    {
        group.MapGet("/projects/{p}/hosted-origins", ListHostedOriginsAsync)
            .DenyApiToken()
            .Produces<HostedOriginListDto>(StatusCodes.Status200OK)
            .WithSummary("The project's live hosted origins, oldest first; at most 10");

        group.MapPost("/projects/{p}/hosted-origins", AddHostedOriginAsync)
            .DenyApiToken()
            .WithContractBodyLimit(ContractSchemaKeys.HostedOriginRequest)
            .Produces<HostedOriginDto>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status200OK)
            .WithSummary("Declare a live https staging origin for the hosted runner");

        // The delegate answers Result, so the 200 declaration is what lets the host's envelope filter render the 204.
        group.MapDelete("/projects/{p}/hosted-origins/{origin}", RemoveHostedOriginAsync)
            .DenyApiToken()
            .WithoutRequestBody()
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status200OK)
            .WithSummary("Remove a live hosted origin of the project");
    }

    private static async Task<Result<HostedOriginListDto>> ListHostedOriginsAsync(
        Guid p,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.Send(new ListHostedOriginsQuery(p), cancellationToken).ConfigureAwait(false);

    private static async Task<Result<HostedOriginDto>> AddHostedOriginAsync(
        Guid p,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (principals.Current is null)
        {
            return Result.Failure<HostedOriginDto>(Unauthenticated);
        }

        // A principal without a tenant must get the pipeline's 401 before body processing.
        RawBodyGuard.RequireResolvedTenant(context.RequestServices);

        var (bytes, tooLarge) = await ReadBodyAsync(context, MaxHostedOriginBytes, null, cancellationToken).ConfigureAwait(false);
        if (tooLarge is not null)
        {
            return Result.Failure<HostedOriginDto>(tooLarge);
        }

        return await mediator.Send(
            new AddHostedOriginCommand(p, bytes, Sha256(bytes), IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result> RemoveHostedOriginAsync(
        Guid p,
        Guid origin,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.Send(new RemoveHostedOriginCommand(p, origin), cancellationToken).ConfigureAwait(false);
}
