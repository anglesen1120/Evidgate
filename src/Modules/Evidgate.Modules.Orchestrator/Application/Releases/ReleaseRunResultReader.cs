using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Releases;

/// <summary>
/// <see cref="IReleaseRunResultReader"/> over the caller's tenant transaction: the runs travel as one JSON parameter, so
/// one statement serves any number of them.
/// </summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
/// <param name="scopes">The ambient tenant scope the org predicate comes from.</param>
internal sealed class ReleaseRunResultReader(ITenantDb db, ITenantScopeAccessor scopes) : IReleaseRunResultReader
{
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ReleaseRunExecution>> ReadAsync(
        Guid projectId,
        IReadOnlyList<ReleaseRunRevision> runs,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runs);

        if (runs.Count == 0)
        {
            return [];
        }

        var rows = await db.QueryAsync<Row>(
            ReleaseRunResultSql.Executions,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                runs = JsonSerializer.Serialize(runs, Wire),
                max_rows = limit + 1,
            },
            cancellationToken).ConfigureAwait(false);

        return [.. rows.Select(row => new ReleaseRunExecution(row.RunId, row.CaseRevisionId, row.ExecutionKey, row.Status, row.Flaky))];
    }

    private sealed class Row
    {
        public Guid RunId { get; set; }

        public Guid CaseRevisionId { get; set; }

        public string ExecutionKey { get; set; } = string.Empty;

        public string? Status { get; set; }

        public bool Flaky { get; set; }
    }
}
