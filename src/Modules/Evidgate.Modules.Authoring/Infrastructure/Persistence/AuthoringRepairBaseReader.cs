using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary><see cref="IAuthoringRepairBaseReader"/> over the caller's open tenant scope.</summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
/// <param name="scopes">The ambient tenant scope the organisation predicate comes from.</param>
internal sealed class AuthoringRepairBaseReader(ITenantDb db, ITenantScopeAccessor scopes) : IAuthoringRepairBaseReader
{
    /// <inheritdoc />
    public async ValueTask<AuthoringRepairBase?> FindAsync(
        Guid projectId,
        Guid runId,
        Guid caseId,
        CancellationToken cancellationToken)
    {
        var orgId = scopes.Require().OrgId;
        var pinned = await db.QueryAsync<PinnedRevisionRow>(
                RepairBaseSql.PinnedRevisions,
                new { org_id = orgId, project_id = projectId, run_id = runId, case_id = caseId },
                cancellationToken)
            .ConfigureAwait(false);

        // No pin and two pins of one case are the same answer: what the run executed for it is not known.
        if (pinned.Count != 1)
        {
            return null;
        }

        var revision = pinned[0];
        var steps = await db.QueryAsync<StepLocatorRow>(
                RepairBaseSql.Locators,
                new { org_id = orgId, project_id = projectId, script_id = revision.ScriptId },
                cancellationToken)
            .ConfigureAwait(false);
        var earlier = await db.QueryAsync<EarlierTestIdRow>(
                RepairBaseSql.EarlierTestIds,
                new { org_id = orgId, project_id = projectId, revision_id = revision.RevisionId },
                cancellationToken)
            .ConfigureAwait(false);

        return new AuthoringRepairBase(
            revision.RevisionId,
            revision.ContentHash,
            [.. steps.Select(step => new AuthoringStepLocator(step.StepNo, step.Strategy, step.Value, step.Name))],
            [.. earlier.Select(used => new AuthoringEarlierTestId(used.StepNo, used.Value))]);
    }
}
