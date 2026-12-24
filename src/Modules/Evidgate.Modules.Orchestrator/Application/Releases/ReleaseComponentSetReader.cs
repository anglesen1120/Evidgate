using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Releases;

/// <summary>
/// <see cref="IReleaseComponentSetReader"/> over the caller's tenant transaction: one set-based statement reads the
/// release and its components, so the reader costs the same whatever the component count and writes nothing.
/// </summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
/// <param name="scopes">The ambient tenant scope the org predicate comes from.</param>
internal sealed class ReleaseComponentSetReader(ITenantDb db, ITenantScopeAccessor scopes) : IReleaseComponentSetReader
{
    /// <inheritdoc />
    public async ValueTask<ReleaseComponents?> FindAsync(
        Guid releaseId,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var rows = await db.QueryAsync<ComponentSetRow>(
            ReleaseSql.ComponentSetByRelease,
            new { release_id = releaseId, org_id = scopes.Require().OrgId, project_id = projectId },
            cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            // Unknown, another tenant's or a sibling project's release: the one null answer.
            return null;
        }

        var components = new List<ReleaseComponentSetMember>(rows.Count);
        foreach (var row in rows)
        {
            if (row.ComponentKey is not null)
            {
                components.Add(new ReleaseComponentSetMember(
                    row.ComponentKey,
                    row.Label,
                    row.Digest,
                    row.EnvironmentRevisionId));
            }
        }

        return new ReleaseComponents(
            string.Equals(rows[0].State, ReleaseStates.Active, StringComparison.Ordinal),
            components)
        {
            Name = rows[0].Name,
        };
    }

    /// <summary>One row of the left join: the release's state and one component, whose columns are all null when it has none.</summary>
    private sealed class ComponentSetRow
    {
        public string State { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string? ComponentKey { get; set; }

        public string? Label { get; set; }

        public string? Digest { get; set; }

        public Guid? EnvironmentRevisionId { get; set; }
    }
}
