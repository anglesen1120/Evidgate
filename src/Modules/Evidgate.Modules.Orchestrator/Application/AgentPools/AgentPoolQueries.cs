using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Orchestrator.Application.AgentPools;

/// <summary>One pool of the org (<c>GET /v1/orgs/{o}/agent-pools/{pool}</c>).</summary>
internal sealed record GetAgentPoolQuery(Guid OrgId, Guid PoolId) : IQuery<Result<AgentPoolDto>>;

/// <summary>Handler of <see cref="GetAgentPoolQuery"/>.</summary>
[Permission(Permissions.AgentPool.Read)]
internal sealed class GetAgentPoolQueryHandler(ITenantDb db, ITenantScopeAccessor scopes)
    : IQueryHandler<GetAgentPoolQuery, Result<AgentPoolDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<AgentPoolDto>> Handle(GetAgentPoolQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(GetAgentPoolQuery));

        var orgId = scopes.Require().OrgId;
        var pool = query.OrgId != orgId
            ? null
            : await db.QuerySingleOrDefaultAsync<AgentPoolDto>(
                AgentPoolSql.ById,
                new { org_id = orgId, id = query.PoolId },
                cancellationToken).ConfigureAwait(false);

        return pool is null ? Result.Failure<AgentPoolDto>(AgentPoolErrors.NotFound) : Result.Success(pool);
    }
}

/// <summary>Keyset page of the org's pools, oldest first (<c>GET /v1/orgs/{o}/agent-pools</c>).</summary>
/// <param name="OrgId">The org from the route.</param>
/// <param name="Cursor">The cursor of the previous page, or null for the first.</param>
/// <param name="Limit">Page size, validated at the edge.</param>
internal sealed record ListAgentPoolsQuery(Guid OrgId, string? Cursor, int Limit) : IQuery<Result<AgentPoolPage>>;

/// <summary>Handler of <see cref="ListAgentPoolsQuery"/>: one statement per page, one extra row for the next.</summary>
[Permission(Permissions.AgentPool.Read)]
internal sealed class ListAgentPoolsQueryHandler(ITenantDb db, ITenantScopeAccessor scopes)
    : IQueryHandler<ListAgentPoolsQuery, Result<AgentPoolPage>>
{
    /// <inheritdoc />
    public async ValueTask<Result<AgentPoolPage>> Handle(ListAgentPoolsQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(ListAgentPoolsQuery));

        var orgId = scopes.Require().OrgId;
        if (query.OrgId != orgId)
        {
            return Result.Failure<AgentPoolPage>(AgentPoolErrors.NotFound);
        }

        var createdAt = default(DateTimeOffset);
        var id = Guid.Empty;
        if (query.Cursor is not null && !KeysetCursor.TryDecode(query.Cursor, out createdAt, out id))
        {
            return Result.Failure<AgentPoolPage>(Error.Invalid(
                "the cursor is not a value this endpoint issued",
                [new ErrorDetail("cursor", "malformed")]));
        }

        var rows = await db.QueryAsync<AgentPoolDto>(
            query.Cursor is null ? AgentPoolSql.FirstPage : AgentPoolSql.NextPage,
            new { org_id = orgId, cursor_created_at = createdAt, cursor_id = id, limit = query.Limit + 1 },
            cancellationToken).ConfigureAwait(false);

        var hasMore = rows.Count > query.Limit;
        IReadOnlyList<AgentPoolDto> page = hasMore ? [.. rows.Take(query.Limit)] : rows;

        return Result.Success(new AgentPoolPage(
            page,
            hasMore ? KeysetCursor.Encode(page[^1].CreatedAt, page[^1].Id) : null));
    }
}
