using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Application.Hosted;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Orchestrator.Endpoints;

/// <summary>The hosted run request route. A person asks from a session: no API token and no CI token reaches it.</summary>
public static partial class OrchestratorEndpoints
{
    /// <summary>The schema's <c>x-max-bytes</c>.</summary>
    internal const int MaxHostedRunBytes = 64 * 1024;

    private static void MapHostedRuns(RouteGroupBuilder group)
    {
        HostedClaimEndpoints.Map(group);
        group.MapPost("/projects/{p}/hosted-runs", CreateHostedRunAsync)
            .WithContractBodyLimit(ContractSchemaKeys.HostedRunRequest)
            .Produces<HostedRunCreated>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Ask for an approved script to run against a declared staging origin");
    }

    private static async Task<Result<HostedRunCreated>> CreateHostedRunAsync(
        Guid p,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (principals.Current is null)
        {
            return Result.Failure<HostedRunCreated>(Unauthenticated);
        }

        // A principal without a tenant must get the pipeline's 401 before body processing.
        RawBodyGuard.RequireResolvedTenant(context.RequestServices);

        var (bytes, tooLarge) = await ReadBodyAsync(context, MaxHostedRunBytes, null, cancellationToken).ConfigureAwait(false);
        return tooLarge is null
            ? await mediator.Send(new CreateHostedRunCommand(p, bytes, IdempotencyKey(context)), cancellationToken)
                .ConfigureAwait(false)
            : Result.Failure<HostedRunCreated>(tooLarge);
    }
}
