using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Queries;

/// <summary><see cref="IFailureFactsReader"/> over the caller's tenant transaction.</summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
/// <param name="scopes">The ambient tenant scope the org predicate comes from.</param>
internal sealed class FailureFactsReader(ITenantDb db, ITenantScopeAccessor scopes) : IFailureFactsReader
{
    /// <inheritdoc />
    public async ValueTask<FailedAttemptFacts?> FindAttemptAsync(
        Guid projectId, Guid runId, string executionKey, int attemptNo, CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<FailedAttemptRow>(
            FailureFactsSql.Attempt,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                run_id = runId,
                execution_key = executionKey,
                attempt_no = attemptNo,
            },
            cancellationToken).ConfigureAwait(false);

        return row is null
            ? null
            : new FailedAttemptFacts(
                row.NormalizedStatus is "failed" or "timed_out" or "error",
                row.TestCaseId,
                row.CaseName,
                row.FailureMessage,
                row.EnvironmentName,
                row.BuildLabel);
    }

    /// <inheritdoc />
    public async ValueTask<RunLabels> FindLabelsAsync(
        Guid projectId, Guid? environmentRevisionId, Guid? releaseId, CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<RunLabelsRow>(
            FailureFactsSql.Labels,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                environment_revision_id = environmentRevisionId,
                release_id = releaseId,
            },
            cancellationToken).ConfigureAwait(false);

        return new RunLabels(row?.EnvironmentName, row?.ReleaseName);
    }
}
