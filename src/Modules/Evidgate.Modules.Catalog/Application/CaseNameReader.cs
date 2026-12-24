using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Catalog.Infrastructure.Persistence;

namespace Evidgate.Modules.Catalog.Application;

/// <summary><see cref="ICaseNameReader"/> over the caller's tenant transaction.</summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
internal sealed class CaseNameReader(ITenantDb db) : ICaseNameReader
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<CaseName>> ReadAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyList<Guid> caseRevisionIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caseRevisionIds);

        if (caseRevisionIds.Count == 0)
        {
            return [];
        }

        var rows = await db.QueryAsync<Row>(
            EvaluationReadSql.CaseNames,
            new { org_id = orgId, project_id = projectId, ids = JsonSerializer.Serialize(caseRevisionIds) },
            cancellationToken).ConfigureAwait(false);

        return [.. rows.Select(row => new CaseName(row.CaseRevisionId, row.CaseId, row.Name))];
    }

    private sealed class Row
    {
        public Guid CaseRevisionId { get; set; }

        public Guid CaseId { get; set; }

        public string Name { get; set; } = string.Empty;
    }
}
