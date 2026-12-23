using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Orchestrator.Endpoints;

public static partial class OrchestratorEndpoints
{
    /// <summary>The rerun body cap: one scope string in a closed object.</summary>
    internal const int MaxRerunBytes = 4 * 1024;

    private static RouteHandlerBuilder MapRerunRoute(this RouteGroupBuilder group) =>
        group.MapPost("/runs/{r}/rerun", RerunRunAsync)
            .WithJsonBodyLimit()
            .WithMetadata(new AcceptsMetadata(
                ["application/json"],
                typeof(RerunRunRequest),
                isOptional: false))
            .Produces<RunRerunCreated>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Create a full or failed-subset rerun of a visible run (05.5.1)");

    private static async Task<Result<RunRerunCreated>> RerunRunAsync(
        Guid r,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (principals.Current is null)
        {
            return Result.Failure<RunRerunCreated>(Unauthenticated);
        }
        RawBodyGuard.RequireResolvedTenant(context.RequestServices);

        var (bytes, tooLarge) = await ReadBodyAsync(context, MaxRerunBytes, null, cancellationToken).ConfigureAwait(false);
        if (tooLarge is not null)
        {
            return Result.Failure<RunRerunCreated>(tooLarge);
        }

        var outcome = await mediator.Send(
            new RerunRunCommand(r, bytes, IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);

        return outcome.IsSuccess
            ? Result.Success(outcome.Value.ToBody(), outcome.Status)
            : Result.Failure<RunRerunCreated>(outcome.Error!);
    }
}
