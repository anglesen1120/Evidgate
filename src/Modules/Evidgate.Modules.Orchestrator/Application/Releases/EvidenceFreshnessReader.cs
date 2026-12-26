using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Releases;

/// <summary><see cref="IEvidenceFreshnessReader"/> over the caller's tenant transaction.</summary>
internal sealed class EvidenceFreshnessReader(ITenantDb db, ITenantScopeAccessor scopes) : IEvidenceFreshnessReader
{
    private static readonly JsonSerializerOptions Rows = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<EvidenceFacts>> ReadAsync(
        Guid? releaseId,
        IReadOnlyList<EvidenceUse> uses,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uses);
        if (uses.Count == 0)
        {
            return [];
        }

        var facts = await db.QueryAsync<EvidenceFacts>(
            EvidenceFreshnessSql.Facts,
            new { org_id = scopes.Require().OrgId, release_id = releaseId, uses = JsonSerializer.Serialize(uses, Rows) },
            cancellationToken).ConfigureAwait(false);

        return [.. facts];
    }
}
