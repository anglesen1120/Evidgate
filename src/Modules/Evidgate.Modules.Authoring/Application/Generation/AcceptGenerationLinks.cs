using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>
/// Writes the requirement and bug links of an accepted generation in the accept's own transaction, so a failure
/// rolls back the published items and cases with them.
/// </summary>
internal static class AcceptGenerationLinks
{
    /// <summary>
    /// The index of the first named case whose parent item is no longer live and active, or null. The parents stay
    /// locked against a change until the accept commits.
    /// </summary>
    /// <param name="db">The tenant-scoped seam inside the accept transaction.</param>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="caseIds">The case ids about to be published, in request order.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal static async Task<int?> InactiveParentIndexAsync(
        ITenantDb db,
        Guid orgId,
        Guid projectId,
        IReadOnlyList<Guid> caseIds,
        CancellationToken cancellationToken)
    {
        var parents = await db.QueryAsync<AuthoringGenerationAcceptLinkSql.ParentRow>(
            AuthoringGenerationAcceptLinkSql.LockCaseParents,
            new { org_id = orgId, project_id = projectId, ids = caseIds.ToArray() },
            cancellationToken).ConfigureAwait(false);
        var live = parents.Where(row => row.Live).Select(row => row.CaseId).ToHashSet();
        for (var index = 0; index < caseIds.Count; index++)
        {
            if (!live.Contains(caseIds[index]))
            {
                return index;
            }
        }

        return null;
    }

    /// <summary>
    /// Inserts the links the run named: one per published item and valid label of a requirement run, or one per
    /// published case of a bug run. A source gone since the run gets no link and the accept still succeeds; the
    /// tally counts it as skipped, as it does a link that already existed.
    /// </summary>
    /// <param name="db">The tenant-scoped seam inside the accept transaction.</param>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="versionIds">The run's pinned requirement versions, in label order.</param>
    /// <param name="bugId">The run's bug, or null.</param>
    /// <param name="published">One entry per published draft: its id and the labels it named.</param>
    /// <param name="actor">The accepting member, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal static async Task<LinkTally> WriteAsync(
        ITenantDb db,
        Guid orgId,
        Guid projectId,
        IReadOnlyList<Guid> versionIds,
        Guid? bugId,
        IReadOnlyList<(Guid EntityId, IReadOnlyList<string> Labels)> published,
        Guid? actor,
        CancellationToken cancellationToken)
    {
        var versions = new List<Guid>();
        var items = new List<Guid>();
        foreach (var (entityId, labels) in published)
        {
            foreach (var label in labels)
            {
                if (GenerationRequirementLabels.TryIndex(label, versionIds.Count, out var index))
                {
                    versions.Add(versionIds[index]);
                    items.Add(entityId);
                }
            }
        }

        var requirementLinks = 0;
        if (items.Count > 0)
        {
            requirementLinks = await db.ExecuteAsync(
                AuthoringGenerationAcceptLinkSql.InsertRequirementLinks,
                new
                {
                    ids = NewIds(items.Count),
                    org_id = orgId,
                    project_id = projectId,
                    version_ids = versions.ToArray(),
                    item_ids = items.ToArray(),
                    membership_id = actor,
                },
                cancellationToken).ConfigureAwait(false);
        }

        var bugLinks = 0;
        if (bugId is { } bug)
        {
            bugLinks = await db.ExecuteAsync(
                AuthoringGenerationAcceptLinkSql.InsertBugLinks,
                new
                {
                    ids = NewIds(published.Count),
                    org_id = orgId,
                    project_id = projectId,
                    bug_id = bug,
                    case_ids = published.Select(entry => entry.EntityId).ToArray(),
                    membership_id = actor,
                },
                cancellationToken).ConfigureAwait(false);
        }

        var wanted = items.Count + (bugId is null ? 0 : published.Count);
        return new LinkTally(requirementLinks, bugLinks, wanted - requirementLinks - bugLinks);
    }

    /// <summary>The links one accept wrote per kind, and how many it named but did not write.</summary>
    internal readonly record struct LinkTally(int Requirement, int Bug, int Skipped);

    private static Guid[] NewIds(int count)
    {
        var ids = new Guid[count];
        for (var index = 0; index < count; index++)
        {
            ids[index] = Guid.CreateVersion7();
        }

        return ids;
    }
}
