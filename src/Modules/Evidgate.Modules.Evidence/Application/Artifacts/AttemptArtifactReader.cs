using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;

namespace Evidgate.Modules.Evidence.Application.Artifacts;

/// <summary><see cref="IAttemptArtifactReader"/> over the caller's tenant transaction.</summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
/// <param name="scopes">The ambient tenant scope the org predicate comes from.</param>
internal sealed class AttemptArtifactReader(ITenantDb db, ITenantScopeAccessor scopes) : IAttemptArtifactReader
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<AttemptArtifact>> ListAsync(
        Guid projectId,
        Guid runId,
        string executionKey,
        int attemptNo,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executionKey);

        return await db.QueryAsync<AttemptArtifact>(
            AttemptArtifactSql.List,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                run_id = runId,
                execution_key = executionKey,
                attempt_no = attemptNo,
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<ExecutionAttempt, IReadOnlyList<AttemptArtifact>>> ListManyAsync(
        Guid projectId,
        Guid runId,
        IReadOnlyCollection<ExecutionAttempt> executions,
        CancellationToken cancellationToken)
    {
        var rows = await db.QueryAsync<WantedArtifact>(
            AttemptArtifactSql.ListMany,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                run_id = runId,
                wanted = JsonSerializer.Serialize(executions.Distinct()
                    .Select(e => new { execution_key = e.ExecutionKey, attempt_no = e.AttemptNo })),
            },
            cancellationToken).ConfigureAwait(false);

        // Grouping keeps the statement's order within each execution.
        return rows
            .GroupBy(row => new ExecutionAttempt(row.ExecutionKey, row.WantedAttemptNo))
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<AttemptArtifact>)
                [
                    .. group.Select(r => new AttemptArtifact(
                        r.Id, r.Kind, r.State, r.AttemptNo, r.AttemptId, r.Checksum, r.CreatedAt)),
                ]);
    }

    private sealed record WantedArtifact(
        string ExecutionKey,
        int WantedAttemptNo,
        Guid Id,
        string Kind,
        string State,
        int AttemptNo,
        Guid? AttemptId,
        string? Checksum,
        DateTimeOffset CreatedAt);
}
