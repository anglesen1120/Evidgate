using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Orchestrator.Application.AgentPools;

/// <summary>Create an agent pool (<c>POST /v1/orgs/{o}/agent-pools</c>).</summary>
/// <param name="OrgId">The org from the route; it must be the request's org.</param>
/// <param name="Body">The raw UTF-8 body, parsed by the handler after authorization.</param>
/// <param name="BodySha256">Hex SHA-256 of <paramref name="Body"/>: what the idempotency store compares.</param>
/// <param name="IdempotencyKey">The caller's <c>Idempotency-Key</c>.</param>
internal sealed record CreateAgentPoolCommand(
    Guid OrgId,
    [property: JsonIgnore] ReadOnlyMemory<byte> Body,
    string BodySha256,
    string IdempotencyKey)
    : ICommand<Result<AgentPoolDto>>, IIdempotentCommand;

/// <summary>
/// Handler of <see cref="CreateAgentPoolCommand"/>. An advisory lock per org makes the count and the insert one step,
/// so parallel creates cannot pass the cap together.
/// </summary>
[AuditedAction("agent_pool.create")]
[Permission(Permissions.AgentPool.Write)]
internal sealed class CreateAgentPoolCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    ICapabilityReader capabilities,
    IAuditTrail audit)
    : ICommandHandler<CreateAgentPoolCommand, Result<AgentPoolDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<AgentPoolDto>> Handle(CreateAgentPoolCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(CreateAgentPoolCommand));

        var orgId = scopes.Require().OrgId;
        if (command.OrgId != orgId)
        {
            return Result.Failure<AgentPoolDto>(AgentPoolErrors.NotFound);
        }

        var (fields, invalid) = AgentPoolBody.ReadCreate(command.Body, capabilities);
        if (fields is null)
        {
            return Result.Failure<AgentPoolDto>(invalid!);
        }

        await db.ExecuteAsync(AgentPoolSql.LockCreates, new { org_id = orgId }, cancellationToken).ConfigureAwait(false);

        // A statement of its own: it starts after the lock is held, so it sees every create that committed meanwhile.
        var count = await db.ScalarAsync<long>(AgentPoolSql.Count, new { org_id = orgId }, cancellationToken)
            .ConfigureAwait(false);
        if (count >= AgentPoolRules.MaxPerOrg)
        {
            return Result.Failure<AgentPoolDto>(AgentPoolErrors.TooMany);
        }

        var created = await db.QuerySingleOrDefaultAsync<AgentPoolDto>(
            AgentPoolSql.Insert,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                pool_key = fields.PoolKey,
                concurrency_cap = fields.ConcurrencyCap,
                capability = fields.Capability,
            },
            cancellationToken).ConfigureAwait(false);
        if (created is null)
        {
            return Result.Failure<AgentPoolDto>(AgentPoolErrors.Exists);
        }

        audit.Describe(new AuditObject(
            "agent_pool",
            created.Id.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal) { ["state"] = created.State }));

        return Result.Success(created, status: 201);
    }
}
