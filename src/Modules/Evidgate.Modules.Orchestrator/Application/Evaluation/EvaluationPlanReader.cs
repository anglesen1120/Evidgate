using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Evaluation;

/// <summary>
/// <see cref="IOrchestratorEvaluationPlan"/> over the caller's tenant transaction. It never opens a connection or a
/// transaction and never commits: the read sees the caller's uncommitted rows and its rollback undoes nothing here
/// because nothing is written.
/// </summary>
/// <param name="db">The Dapper path over the ambient scope; it demands an active scope before it touches the database.</param>
internal sealed class EvaluationPlanReader(ITenantDb db) : IOrchestratorEvaluationPlan
{
    /// <inheritdoc />
    public async ValueTask<EvaluationRunPlan?> GetEvaluationRunPlanAsync(
        Guid orgId,
        Guid runId,
        CancellationToken cancellationToken)
    {
        var rows = await db.QueryAsync<PlanRow>(
            EvaluationPlanSql.LoadPlan,
            new { org_id = orgId, run_id = runId },
            cancellationToken).ConfigureAwait(false);

        // The header repeats on every row; the left join leaves the execution columns null when the run planned nothing.
        if (rows.Count == 0)
        {
            return null;
        }

        var header = rows[0];

        var executions = new List<EvaluationPlannedExecution>(rows.Count);
        foreach (var row in rows)
        {
            if (row.ExecutionKey is not { } executionKey
                || row.CaseRevisionId is not { } caseRevisionId
                || row.VariantHash is not { } variantHash)
            {
                continue;
            }

            executions.Add(new EvaluationPlannedExecution(executionKey, caseRevisionId, row.Required is true, variantHash));
        }

        var scope = new RunScopeInfo(header.RerunScope, header.SourceEvidenceRevisionId);

        // A subset run plans only its own executions; the manifest it shares still counts its parent's whole plan.
        return new EvaluationRunPlan(
            header.PolicyRevisionId,
            header.ProjectId,
            header.Purpose,
            header.IsFork,
            scope.IsSubset ? executions.Count : header.PlannedCount,
            header.SuiteRevisionId,
            scope,
            executions);
    }

    /// <inheritdoc />
    public async ValueTask<EvaluationRunHeader?> GetEvaluationRunHeaderAsync(
        Guid orgId,
        Guid runId,
        CancellationToken cancellationToken) =>
        await db.QuerySingleOrDefaultAsync<HeaderRow>(
            EvaluationPlanSql.LoadHeader,
            new { org_id = orgId, run_id = runId },
            cancellationToken).ConfigureAwait(false) is { } row
            ? new EvaluationRunHeader(
                row.ProjectId,
                row.PolicyRevisionId,
                row.Purpose,
                row.IsFork,
                row.SuiteRevisionId,
                row.RunState)
            : null;

    /// <summary>
    /// One row as <see cref="EvaluationPlanSql.LoadPlan"/> returns it (snake_case → PascalCase, Dapper's underscore map).
    /// The execution columns are nullable because a run with no planned execution answers a header-only row.
    /// </summary>
    private sealed class PlanRow
    {
        public Guid? PolicyRevisionId { get; set; }

        public Guid ProjectId { get; set; }

        public string Purpose { get; set; } = string.Empty;

        public bool IsFork { get; set; }

        public int PlannedCount { get; set; }

        public Guid SuiteRevisionId { get; set; }

        public string? RerunScope { get; set; }

        public Guid? SourceEvidenceRevisionId { get; set; }

        public string? ExecutionKey { get; set; }

        public Guid? CaseRevisionId { get; set; }

        public bool? Required { get; set; }

        public string? VariantHash { get; set; }
    }

    /// <summary>One row as <see cref="EvaluationPlanSql.LoadHeader"/> returns it.</summary>
    private sealed class HeaderRow
    {
        public Guid ProjectId { get; set; }

        public Guid? PolicyRevisionId { get; set; }

        public string Purpose { get; set; } = string.Empty;

        public bool IsFork { get; set; }

        public Guid SuiteRevisionId { get; set; }

        public string RunState { get; set; } = string.Empty;
    }
}
