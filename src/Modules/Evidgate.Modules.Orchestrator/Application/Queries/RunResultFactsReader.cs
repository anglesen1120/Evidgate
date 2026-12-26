using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Queries;

/// <summary><see cref="IRunResultFactsReader"/> over the caller's tenant transaction.</summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
/// <param name="scopes">The ambient tenant scope the org predicate comes from.</param>
internal sealed class RunResultFactsReader(ITenantDb db, ITenantScopeAccessor scopes) : IRunResultFactsReader
{
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <inheritdoc />
    public async ValueTask<RunRevisionLookup> FindRevisionAsync(
        Guid projectId, Guid runId, int? revisionNo, CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<RevisionRow>(
            RunResultFactsSql.Revision,
            new { org_id = scopes.Require().OrgId, project_id = projectId, run_id = runId, revision_no = revisionNo },
            cancellationToken).ConfigureAwait(false);

        return row is null
            ? new RunRevisionLookup(RunFound: false, null)
            : new RunRevisionLookup(RunFound: true, row.ToFacts());
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RunRevisionFacts>> ReadRevisionsAsync(
        Guid projectId, IReadOnlyList<ReleaseRunRevision> revisions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(revisions);

        if (revisions.Count == 0)
        {
            return [];
        }

        var rows = await db.QueryAsync<RevisionRow>(
            RunResultFactsSql.Revisions,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                runs = JsonSerializer.Serialize(revisions, Wire),
            },
            cancellationToken).ConfigureAwait(false);

        return [.. rows.Select(row => row.ToFacts()!)];
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ExecutionAttemptFacts>> ReadAttemptFactsAsync(
        Guid projectId,
        Guid runId,
        int revisionNo,
        IReadOnlyList<string> executionKeys,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(executionKeys);

        if (executionKeys.Count == 0)
        {
            return [];
        }

        var rows = await db.QueryAsync<ExecutionAttemptFacts>(
            RunResultFactsSql.AttemptFacts,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                run_id = runId,
                revision_no = revisionNo,
                execution_keys = JsonSerializer.Serialize(executionKeys),
            },
            cancellationToken).ConfigureAwait(false);

        return rows;
    }

    private sealed class RevisionRow
    {
        public Guid RunId { get; set; }

        public int? RevisionNo { get; set; }

        public string? Completeness { get; set; }

        public string[]? Missing { get; set; }

        internal RunRevisionFacts? ToFacts() =>
            RevisionNo is { } number && Completeness is { } completeness
                ? new RunRevisionFacts(RunId, number, completeness, Missing ?? [])
                : null;
    }
}
