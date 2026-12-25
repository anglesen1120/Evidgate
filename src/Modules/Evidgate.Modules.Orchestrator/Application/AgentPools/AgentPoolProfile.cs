using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.AgentPools;

/// <summary>The database side of a pool's execution profile, shared by the create and change handlers.</summary>
internal static class AgentPoolProfile
{
    private const string UnknownProject = "unknown_project";

    /// <summary>Accepts the member against the capability the pool will have, and its projects against the org's.</summary>
    internal static async ValueTask<(ExecutionProfileFields? Fields, Error? Error)> ReadAsync(
        ITenantDb db,
        Guid orgId,
        JsonElement member,
        string capability,
        ICapabilityReader reader,
        ContractSchemaSet schemas,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(capability);
        var pool = reader.Read(document.RootElement, "/capability");
        if (!pool.IsSuccess)
        {
            return (null, pool.Error);
        }

        var (fields, invalid) = ExecutionProfileBody.Read(member, pool.Value, schemas);
        if (fields is null)
        {
            return (null, invalid);
        }

        var unknown = await db.QuerySingleOrDefaultAsync<int?>(
            AgentPoolSql.UnknownProject,
            new { org_id = orgId, projects = JsonSerializer.Serialize(fields.ProjectIds) },
            cancellationToken).ConfigureAwait(false);
        return unknown is { } position
            ? (null, ExecutionProfileBody.Refused([new ErrorDetail(
                string.Create(CultureInfo.InvariantCulture, $"{ExecutionProfileBody.Path}/project_ids/{position}"),
                UnknownProject)]))
            : (fields, null);
    }

    /// <summary>Stores the project list of a pool whose own row this transaction has just written.</summary>
    internal static async ValueTask AddProjectsAsync(
        ITenantDb db,
        Guid orgId,
        Guid poolId,
        IReadOnlyList<Guid> projects,
        CancellationToken cancellationToken) =>
        await db.ExecuteAsync(
            AgentPoolSql.AddProjects,
            new { org_id = orgId, id = poolId, projects = JsonSerializer.Serialize(projects) },
            cancellationToken).ConfigureAwait(false);
}
