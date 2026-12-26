using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Application.Jobs;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Orchestrator.Endpoints;

public static partial class OrchestratorEndpoints
{
    private const int MaxHeartbeatBytes = 1024;

    /// <summary>The two routes an agent token may call.</summary>
    private static void MapJobs(RouteGroupBuilder group)
    {
        group.MapPost("/agents/jobs/claim", ClaimJobAsync)
            .AllowAgent()
            .WithoutRequestBody()
            .WithTags("jobs")
            .Produces<JobClaimDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status409Conflict)
            .WithSummary("Lease the oldest queued job of the agent's pool");

        group.MapPost("/jobs/{j}/heartbeat", HeartbeatJobAsync)
            .AllowAgent()
            .AllowHostedJob()
            .WithJsonBodyLimit()
            .Accepts<JobHeartbeatRequest>("application/json")
            .WithTags("jobs")
            .Produces<JobHeartbeatDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Extend a job lease and report that the job runs or finished");
    }

    private static async Task<Result<JobClaimDto>> ClaimJobAsync(
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (principals.Current is null)
        {
            return Result.Failure<JobClaimDto>(Unauthenticated);
        }

        RawBodyGuard.RequireResolvedTenant(context.RequestServices);
        return await mediator
            .Send(new ClaimJobCommand(principals.Current.CredentialId ?? string.Empty, IdempotencyKey(context)), cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<Result<JobHeartbeatDto>> HeartbeatJobAsync(
        Guid j,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (principals.Current is null)
        {
            return Result.Failure<JobHeartbeatDto>(Unauthenticated);
        }

        RawBodyGuard.RequireResolvedTenant(context.RequestServices);
        var (bytes, tooLarge) = await ReadBodyAsync(context, MaxHeartbeatBytes, null, cancellationToken).ConfigureAwait(false);
        return tooLarge is not null
            ? Result.Failure<JobHeartbeatDto>(tooLarge)
            : await mediator.Send(new HeartbeatJobCommand(j, bytes), cancellationToken).ConfigureAwait(false);
    }
}
