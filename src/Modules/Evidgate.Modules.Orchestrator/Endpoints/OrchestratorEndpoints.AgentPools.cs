using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Application.AgentPools;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Orchestrator.Endpoints;

/// <summary>
/// The agent pool routes. They name no project, so no API token reaches them; the pool's path member is
/// <c>{pool}</c> because <c>{p}</c> means a project everywhere.
/// </summary>
public static partial class OrchestratorEndpoints
{
    /// <summary>A 16 KiB capability and a profile of at most as much again, with room to name an oversized one.</summary>
    internal const int MaxAgentPoolBytes = 64 * 1024;

    private static void MapAgentPools(RouteGroupBuilder group)
    {
        group.MapPost("/orgs/{o}/agent-pools", CreateAgentPoolAsync)
            .WithJsonBodyLimit()
            .Accepts<AgentPoolCreateRequest>("application/json")
            .Produces<AgentPoolDto>(StatusCodes.Status201Created)
            // Replaces the 200 inferred from the Result<T> return type, which would publish the envelope's schemas.
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Create an agent pool");

        group.MapGet("/orgs/{o}/agent-pools", ListAgentPoolsAsync)
            .Produces<AgentPoolPage>(StatusCodes.Status200OK)
            .WithSummary("Cursor list of the organization's agent pools, oldest first");

        group.MapGet("/orgs/{o}/agent-pools/{pool}", GetAgentPoolAsync)
            .Produces<AgentPoolDto>(StatusCodes.Status200OK)
            .WithSummary("One agent pool, with its ETag");

        group.MapPatch("/orgs/{o}/agent-pools/{pool}", UpdateAgentPoolAsync)
            .WithJsonBodyLimit()
            .Accepts<AgentPoolPatchRequest>("application/json")
            .Produces<AgentPoolDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status412PreconditionFailed)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Change, disable or enable an agent pool; If-Match is required, a stale one is 412");
    }

    private static async Task<Result<AgentPoolDto>> CreateAgentPoolAsync(
        Guid o,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (principals.Current is null)
        {
            return Result.Failure<AgentPoolDto>(Unauthenticated);
        }
        // A principal without a tenant must get the pipeline's 401 before body processing.
        RawBodyGuard.RequireResolvedTenant(context.RequestServices);

        var (bytes, tooLarge) = await ReadBodyAsync(context, MaxAgentPoolBytes, null, cancellationToken).ConfigureAwait(false);
        if (tooLarge is not null)
        {
            return Result.Failure<AgentPoolDto>(tooLarge);
        }

        return WithETag(context, await mediator.Send(
            new CreateAgentPoolCommand(o, bytes, Sha256(bytes), IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false));
    }

    private static async Task<Result<AgentPoolPage>> ListAgentPoolsAsync(
        Guid o,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (LimitError(context.Request.Query["limit"], out var limit) is { } error)
        {
            return Result.Failure<AgentPoolPage>(error);
        }

        var cursor = context.Request.Query["cursor"].ToString();

        return await mediator.Send(
            new ListAgentPoolsQuery(o, string.IsNullOrEmpty(cursor) ? null : cursor, limit),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<AgentPoolDto>> GetAgentPoolAsync(
        Guid o,
        Guid pool,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        WithETag(context, await mediator.Send(new GetAgentPoolQuery(o, pool), cancellationToken).ConfigureAwait(false));

    private static async Task<Result<AgentPoolDto>> UpdateAgentPoolAsync(
        Guid o,
        Guid pool,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (principals.Current is null)
        {
            return Result.Failure<AgentPoolDto>(Unauthenticated);
        }
        RawBodyGuard.RequireResolvedTenant(context.RequestServices);

        if (EntityTag.ReadIfMatch(context.Request.Headers.IfMatch.ToString(), out var version) is { } header)
        {
            return Result.Failure<AgentPoolDto>(header);
        }

        var (bytes, tooLarge) = await ReadBodyAsync(context, MaxAgentPoolBytes, null, cancellationToken).ConfigureAwait(false);
        if (tooLarge is not null)
        {
            return Result.Failure<AgentPoolDto>(tooLarge);
        }

        return WithETag(context, await mediator.Send(
            new UpdateAgentPoolCommand(o, pool, version, bytes, Sha256(bytes), IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false));
    }

    private static Result<AgentPoolDto> WithETag(HttpContext context, Result<AgentPoolDto> result)
    {
        if (result.IsSuccess)
        {
            context.Response.Headers.ETag = EntityTag.ForVersion(result.Value.Version);
        }

        return result;
    }
}
