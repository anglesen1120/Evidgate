using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Runs;

/// <summary>
/// <see cref="IScriptRunFactsReader"/> over the caller's tenant transaction: the run ids travel as one JSON parameter,
/// so one statement serves any number of runs.
/// </summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
/// <param name="scopes">The ambient tenant scope the organisation predicate comes from.</param>
internal sealed class ScriptRunFactsReader(ITenantDb db, ITenantScopeAccessor scopes) : IScriptRunFactsReader
{
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <inheritdoc />
    public async Task<IReadOnlyList<ScriptRunFacts>> ReadAsync(
        Guid projectId,
        Guid? testCaseId,
        IReadOnlyList<Guid> runIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runIds);
        if (runIds.Count == 0)
        {
            return [];
        }

        var ids = runIds.Select(runId => new { RunId = runId });
        var rows = await db.QueryAsync<Row>(
                ScriptRunFactsSql.Facts,
                new
                {
                    org_id = scopes.Require().OrgId,
                    project_id = projectId,
                    test_case_id = testCaseId,
                    run_ids = JsonSerializer.Serialize(ids, Wire),
                },
                cancellationToken)
            .ConfigureAwait(false);

        return
        [
            .. rows.Select(row => new ScriptRunFacts(
                row.RunId,
                row.Canceled,
                row.RevisionId,
                row.RevisionNo,
                row.FinishedAt,
                row.Origin,
                row.TestCommit,
                row.EnvironmentRevisionId,
                row.ComponentsJson,
                row.CaseRevisionId,
                row.CaseRevisions,
                row.Required,
                row.PassedFirst,
                row.PassedLater,
                row.AttemptNo,
                row.IsFork,
                row.PartialRerun)),
        ];
    }

    private sealed class Row
    {
        public Guid RunId { get; set; }

        public bool Canceled { get; set; }

        public Guid? RevisionId { get; set; }

        public int RevisionNo { get; set; }

        public DateTimeOffset? FinishedAt { get; set; }

        public string Origin { get; set; } = "unknown";

        public string? TestCommit { get; set; }

        public Guid? EnvironmentRevisionId { get; set; }

        public string ComponentsJson { get; set; } = "{}";

        public Guid? CaseRevisionId { get; set; }

        public int CaseRevisions { get; set; }

        public int Required { get; set; }

        public int PassedFirst { get; set; }

        public int PassedLater { get; set; }

        public int? AttemptNo { get; set; }

        public bool IsFork { get; set; }

        public bool PartialRerun { get; set; }
    }
}
