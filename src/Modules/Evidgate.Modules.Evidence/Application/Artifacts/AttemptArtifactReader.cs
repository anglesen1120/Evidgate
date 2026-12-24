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
}
