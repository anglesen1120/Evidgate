using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Contracts.Validation;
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
    Lazy<ContractSchemaSet> schemas,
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

        ExecutionProfileFields? profile = null;
        if (fields.ExecutionProfile is { ValueKind: not JsonValueKind.Null } member)
        {
            (profile, invalid) = await AgentPoolProfile
                .ReadAsync(db, orgId, member, fields.Capability!, capabilities, schemas.Value, cancellationToken)
                .ConfigureAwait(false);
            if (profile is null)
            {
                return Result.Failure<AgentPoolDto>(invalid!);
            }
        }

        var inserted = await InsertAsync(orgId, fields, profile, cancellationToken).ConfigureAwait(false);
        if (!inserted.IsSuccess)
        {
            return Result.Failure<AgentPoolDto>(inserted.Error!);
        }

        var created = (await db.QuerySingleOrDefaultAsync<AgentPoolDto>(
            AgentPoolSql.ById,
            new { org_id = orgId, id = inserted.Value },
            cancellationToken).ConfigureAwait(false))!;

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["state"] = created.State };
        if (profile is not null)
        {
            metadata["fields"] = "execution_profile";
        }

        audit.Describe(new AuditObject("agent_pool", created.Id.ToString("D"), Metadata: metadata));

        return Result.Success(created, status: 201);
    }

    /// <summary>The new pool's id: the row and its projects, under the organization's cap.</summary>
    private async ValueTask<Result<Guid>> InsertAsync(
        Guid orgId,
        AgentPoolFields fields,
        ExecutionProfileFields? profile,
        CancellationToken cancellationToken)
    {
        await db.ExecuteAsync(AgentPoolSql.LockCreates, new { org_id = orgId }, cancellationToken).ConfigureAwait(false);

        // A statement of its own: it starts after the lock is held, so it sees every create that committed meanwhile.
        var count = await db.ScalarAsync<long>(AgentPoolSql.Count, new { org_id = orgId }, cancellationToken)
            .ConfigureAwait(false);
        if (count >= AgentPoolRules.MaxPerOrg)
        {
            return Result.Failure<Guid>(AgentPoolErrors.TooMany);
        }

        var id = await db.QuerySingleOrDefaultAsync<Guid?>(
            AgentPoolSql.Insert,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                pool_key = fields.PoolKey,
                concurrency_cap = fields.ConcurrencyCap,
                capability = fields.Capability,
                execution_profile = profile?.Profile,
            },
            cancellationToken).ConfigureAwait(false);
        if (id is null)
        {
            return Result.Failure<Guid>(AgentPoolErrors.Exists);
        }

        if (profile is not null)
        {
            await AgentPoolProfile.AddProjectsAsync(db, orgId, id.Value, profile.ProjectIds, cancellationToken)
                .ConfigureAwait(false);
        }

        return Result.Success(id.Value);
    }
}
