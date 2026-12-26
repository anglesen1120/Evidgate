using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Policy.Contracts;
using Evidgate.Modules.Policy.Domain;
using Evidgate.Modules.Policy.Infrastructure.Persistence;

namespace Evidgate.Modules.Policy.Application.Queries;

/// <summary>
/// The one mapping of a stored release decision row to its contract body, shared by the decision route and by the other
/// modules that show a decision.
/// </summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
/// <param name="scopes">The ambient tenant scope the org predicate comes from.</param>
internal sealed class ReleaseDecisionReader(ITenantDb db, ITenantScopeAccessor scopes) : IReleaseDecisionReader
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <inheritdoc />
    public ValueTask<ReleaseDecision?> FindLatestAsync(Guid releaseId, Guid projectId, CancellationToken cancellationToken) =>
        ReadAsync(
            ReleaseDecisionSql.LatestOfProject,
            releaseId,
            new { org_id = scopes.Require().OrgId, release_id = releaseId, project_id = projectId },
            cancellationToken);

    /// <inheritdoc />
    public ValueTask<ReleaseDecision?> FindAsync(
        Guid releaseId, Guid projectId, Guid decisionId, CancellationToken cancellationToken) =>
        ReadAsync(
            ReleaseDecisionSql.ByIdOfProject,
            releaseId,
            new { org_id = scopes.Require().OrgId, release_id = releaseId, project_id = projectId, decision_id = decisionId },
            cancellationToken);

    /// <summary>The newest stored decision of a release whose project the caller already proved, or null.</summary>
    /// <param name="releaseId">The release.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal ValueTask<ReleaseDecision?> FindLatestAsync(Guid releaseId, CancellationToken cancellationToken) =>
        ReadAsync(
            ReleaseDecisionSql.Latest,
            releaseId,
            new { org_id = scopes.Require().OrgId, release_id = releaseId },
            cancellationToken);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ReleaseDecisionSummary>> FindLatestSummariesAsync(
        IReadOnlyList<Guid> releaseIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(releaseIds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(releaseIds.Count, 200);

        if (releaseIds.Count == 0)
        {
            return [];
        }

        var rows = await db.QueryAsync<ReleaseDecisionSummary>(
            ReleaseDecisionSql.LatestOfReleases,
            new { org_id = scopes.Require().OrgId, ids = releaseIds.Distinct().ToArray() },
            cancellationToken).ConfigureAwait(false);

        return [.. rows];
    }

    private async ValueTask<ReleaseDecision?> ReadAsync(string sql, Guid releaseId, object parameters, CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<Row>(sql, parameters, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var components = JsonSerializer.Deserialize<List<ComponentEvaluation>>(row.ComponentEvaluations, Options) ?? [];
        var manualInputs = row.ManualInputs is null
            ? []
            : JsonSerializer.Deserialize<List<ReleaseManualInput>>(row.ManualInputs, Options) ?? [];
        return new ReleaseDecision(
            ReleaseDecisionStatus.Aggregated,
            row.DecisionValue,
            releaseId,
            row.Id,
            row.PolicyRevisionId,
            row.Completeness,
            row.Reasons,
            [.. components.Select(c => new ReleaseComponentDecision(c.ComponentId, c.RunId, c.EvidenceRevision, c.Status, c.Decision, c.Reasons))],
            manualInputs,
            row.InputsHash,
            row.CreatedAt);
    }

    private sealed class Row
    {
        public Guid Id { get; set; }

        public Guid PolicyRevisionId { get; set; }

        public string ComponentEvaluations { get; set; } = "[]";

        public string Completeness { get; set; } = string.Empty;

        public string DecisionValue { get; set; } = string.Empty;

        public string[] Reasons { get; set; } = [];

        public string? ManualInputs { get; set; }

        public string InputsHash { get; set; } = string.Empty;

        public DateTimeOffset CreatedAt { get; set; }
    }
}
