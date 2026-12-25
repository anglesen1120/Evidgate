using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Queries;

/// <summary><see cref="IIncidentAttemptFacts"/> over the caller's tenant transaction.</summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
/// <param name="scopes">The ambient tenant scope the org predicate comes from.</param>
internal sealed class IncidentAttemptFactsReader(ITenantDb db, ITenantScopeAccessor scopes) : IIncidentAttemptFacts
{
    /// <inheritdoc />
    public async ValueTask<IncidentAttemptFacts?> FindAsync(
        Guid projectId, Guid runId, Guid attemptId, CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<IncidentAttemptFacts>(
            IncidentAttemptFactsSql.Find,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                run_id = runId,
                attempt_id = attemptId,
            },
            cancellationToken).ConfigureAwait(false);

        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, int>> FindAttemptNumbersAsync(
        Guid projectId, Guid runId, IReadOnlyCollection<Guid> attemptIds, CancellationToken cancellationToken)
    {
        var rows = await db.QueryAsync<AttemptNumber>(
            IncidentAttemptFactsSql.Numbers,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                run_id = runId,
                attempt_ids = JsonSerializer.Serialize(attemptIds),
            },
            cancellationToken).ConfigureAwait(false);

        return rows.ToDictionary(row => row.AttemptId, row => row.AttemptNo);
    }

    private sealed record AttemptNumber(Guid AttemptId, int AttemptNo);
}
