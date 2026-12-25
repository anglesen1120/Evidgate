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
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Orchestrator.Application.AgentPools;

/// <summary>Change a pool's cap, capability or state (<c>PATCH /v1/orgs/{o}/agent-pools/{pool}</c>).</summary>
/// <param name="OrgId">The org from the route.</param>
/// <param name="PoolId">The pool from the route.</param>
/// <param name="Version">The version <c>If-Match</c> named.</param>
/// <param name="Body">The raw UTF-8 body, parsed by the handler after authorization.</param>
/// <param name="BodySha256">Hex SHA-256 of <paramref name="Body"/>.</param>
/// <param name="IdempotencyKey">The caller's <c>Idempotency-Key</c>.</param>
internal sealed record UpdateAgentPoolCommand(
    Guid OrgId,
    Guid PoolId,
    int Version,
    [property: JsonIgnore] ReadOnlyMemory<byte> Body,
    string BodySha256,
    string IdempotencyKey)
    : ICommand<Result<AgentPoolDto>>, IIdempotentCommand;

/// <summary>Handler of <see cref="UpdateAgentPoolCommand"/>: one guarded update, so of two changes one wins.</summary>
[AuditedAction("agent_pool.update")]
[Permission(Permissions.AgentPool.Write)]
internal sealed class UpdateAgentPoolCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    ICapabilityReader capabilities,
    Lazy<ContractSchemaSet> schemas,
    IAuditTrail audit)
    : ICommandHandler<UpdateAgentPoolCommand, Result<AgentPoolDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<AgentPoolDto>> Handle(UpdateAgentPoolCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(UpdateAgentPoolCommand));

        var orgId = scopes.Require().OrgId;
        if (command.OrgId != orgId)
        {
            return Result.Failure<AgentPoolDto>(AgentPoolErrors.NotFound);
        }

        var (fields, invalid) = AgentPoolBody.ReadChange(command.Body, capabilities);
        if (fields is null)
        {
            return Result.Failure<AgentPoolDto>(invalid!);
        }

        ExecutionProfileFields? profile = null;
        if (fields.ExecutionProfile is { ValueKind: not JsonValueKind.Null } member)
        {
            var current = await db.QuerySingleOrDefaultAsync<PoolCapabilityRow>(
                AgentPoolSql.LockCapability,
                new { org_id = orgId, id = command.PoolId },
                cancellationToken).ConfigureAwait(false);
            if (current is null || current.Version != command.Version)
            {
                return Result.Failure<AgentPoolDto>(
                    current is null ? AgentPoolErrors.NotFound : AgentPoolErrors.Stale(current.Version));
            }

            (profile, invalid) = await AgentPoolProfile
                .ReadAsync(
                    db, orgId, member, fields.Capability ?? current.Capability, capabilities, schemas.Value, cancellationToken)
                .ConfigureAwait(false);
            if (profile is null)
            {
                return Result.Failure<AgentPoolDto>(invalid!);
            }
        }

        var written = await db.QuerySingleOrDefaultAsync<Guid?>(
            AgentPoolSql.Update,
            new
            {
                org_id = orgId,
                id = command.PoolId,
                version = command.Version,
                concurrency_cap = fields.ConcurrencyCap,
                capability = fields.Capability,
                state = fields.State,
                set_profile = fields.ExecutionProfile is not null,
                execution_profile = profile?.Profile,
            },
            cancellationToken).ConfigureAwait(false);
        if (written is not null && fields.ExecutionProfile is not null)
        {
            await db.ExecuteAsync(AgentPoolSql.ClearProjects, new { org_id = orgId, id = command.PoolId }, cancellationToken)
                .ConfigureAwait(false);
            if (profile is not null)
            {
                await AgentPoolProfile.AddProjectsAsync(db, orgId, command.PoolId, profile.ProjectIds, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        var updated = await db.QuerySingleOrDefaultAsync<AgentPoolDto>(
            AgentPoolSql.ById,
            new { org_id = orgId, id = command.PoolId },
            cancellationToken).ConfigureAwait(false);
        if (written is null || updated is null)
        {
            return Result.Failure<AgentPoolDto>(
                updated is null ? AgentPoolErrors.NotFound : AgentPoolErrors.Stale(updated.Version));
        }

        audit.Describe(new AuditObject(
            "agent_pool",
            updated.Id.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["fields"] = Named(fields),
                ["state"] = updated.State,
            }));

        return Result.Success(updated);
    }

    private sealed record PoolCapabilityRow(string Capability, int Version);

    /// <summary>The names of the members the change carried, never their values.</summary>
    private static string Named(AgentPoolFields fields) => string.Join(
        ',',
        new[]
        {
            fields.ConcurrencyCap is null ? null : "concurrency_cap",
            fields.Capability is null ? null : "capability",
            fields.State is null ? null : "state",
            fields.ExecutionProfile is null ? null : "execution_profile",
        }.OfType<string>());
}
