using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Releases;

/// <summary><see cref="IReleaseTargetReader"/> over the caller's tenant transaction.</summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
/// <param name="scopes">The ambient tenant scope the org predicate comes from.</param>
internal sealed class ReleaseTargetReader(ITenantDb db, ITenantScopeAccessor scopes) : IReleaseTargetReader
{
    /// <inheritdoc />
    public async ValueTask<ReleaseTarget> FindAsync(Guid releaseId, Guid projectId, CancellationToken cancellationToken)
    {
        var state = await db.QuerySingleOrDefaultAsync<string>(
            ReleaseSql.RunReleaseTarget,
            new { release_id = releaseId, org_id = scopes.Require().OrgId, project_id = projectId },
            cancellationToken).ConfigureAwait(false);

        return state switch
        {
            null => ReleaseTarget.NotFound,
            ReleaseStates.Draft => ReleaseTarget.Draft,
            _ => ReleaseTarget.Bindable,
        };
    }
}
