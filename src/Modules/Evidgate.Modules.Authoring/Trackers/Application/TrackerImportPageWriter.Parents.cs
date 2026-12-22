using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;

namespace Evidgate.Modules.Authoring.Trackers.Application;

// Parent linking: a child may arrive before its parent, on the same page, a later one or a later run.
internal sealed partial class TrackerImportPageWriter
{
    // A page that names another parent for a waiting child supersedes the older pair; keeping it would link the old
    // parent as soon as that one arrived.
    private static List<PendingParent> StillNamed(IReadOnlyList<PendingParent> retry, List<ImportedIssue> page)
    {
        var named = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var issue in page)
        {
            named[issue.ProviderId] = issue.ParentProviderId;
        }

        return [.. retry.Where(pending => !named.TryGetValue(pending.ChildProviderId, out var parent) || parent == pending.ParentProviderId)];
    }

    /// <summary>
    /// Links children still waiting for a parent, from earlier pages or this one. A parent created later in the page is
    /// found here, so a child listed before its parent does not wait for the next page.
    /// </summary>
    private async ValueTask<Result> LinkWaitingAsync(
        ImportScope scope,
        IReadOnlyList<PendingParent> retry,
        Dictionary<string, PendingParent> unresolved,
        ImportTally tally,
        CancellationToken cancellationToken)
    {
        var waiting = retry.Concat(unresolved.Values).DistinctBy(pending => pending.ChildProviderId).ToList();
        unresolved.Clear();
        var parents = await ResolveParentsAsync(scope, waiting.Select(pending => pending.ParentProviderId), cancellationToken).ConfigureAwait(false);
        foreach (var pending in waiting)
        {
            var linked = await RetryParentAsync(scope, pending, ParentOf(parents, pending.ParentProviderId), tally, cancellationToken).ConfigureAwait(false);
            if (!linked.IsSuccess)
            {
                return Result.Failure(linked.Error!);
            }

            if (linked.Value is false)
            {
                unresolved[pending.ChildProviderId] = pending;
            }
        }

        return Result.Success();
    }

    /// <returns>True when the child now has its parent or needs none, false when the parent is still missing.</returns>
    private async ValueTask<Result<bool>> RetryParentAsync(
        ImportScope scope,
        PendingParent pending,
        Guid? parent,
        ImportTally tally,
        CancellationToken cancellationToken)
    {
        if (parent is null)
        {
            return Result.Success(false);
        }

        var itemId = await db.ScalarAsync<Guid?>(
            TrackerImportSql.ItemOfProviderId,
            new { org_id = scope.OrgId, project_id = scope.ProjectId, connection_id = scope.ConnectionId, provider_id = pending.ChildProviderId },
            cancellationToken).ConfigureAwait(false);
        var child = itemId is null
            ? null
            : await db.QuerySingleOrDefaultAsync<ImportedRequirementRow>(
                TrackerImportSql.RequirementOfItem,
                new { org_id = scope.OrgId, project_id = scope.ProjectId, item_id = itemId },
                cancellationToken).ConfigureAwait(false);

        if (child is null || child.Deleted || child.ParentRequirementId == parent
            || await WouldCloseLoopAsync(scope, child.Id, parent.Value, cancellationToken).ConfigureAwait(false))
        {
            return Result.Success(true);
        }

        var current = new RequirementIdentity(child.Kind, child.Title, child.ExternalRef, child.FeatureNodeId, child.ParentRequirementId);
        var linked = await WriteEditAsync(scope, child.Id, child.RowVersion, current with { ParentRequirementId = parent }, current, null, cancellationToken).ConfigureAwait(false);
        if (!linked.IsSuccess)
        {
            return Result.Failure<bool>(linked.Error!);
        }

        tally.Updated++;
        return Result.Success(true);
    }

    private async ValueTask<Guid?> ResolveParentAsync(ImportScope scope, string? parentProviderId, CancellationToken cancellationToken) =>
        parentProviderId is null
            ? null
            : await db.ScalarAsync<Guid?>(
                TrackerImportSql.RequirementOfProviderId,
                new { org_id = scope.OrgId, project_id = scope.ProjectId, connection_id = scope.ConnectionId, provider_id = parentProviderId },
                cancellationToken).ConfigureAwait(false);

    /// <summary>The requirement of each parent provider id that is already imported; the first match per id wins.</summary>
    private async ValueTask<Dictionary<string, Guid>> ResolveParentsAsync(
        ImportScope scope,
        IEnumerable<string?> parentProviderIds,
        CancellationToken cancellationToken)
    {
        var ids = parentProviderIds.OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        var found = new Dictionary<string, Guid>(StringComparer.Ordinal);
        if (ids.Length == 0)
        {
            return found;
        }

        var rows = await db.QueryAsync<ProviderRequirementRow>(
            TrackerImportSql.RequirementsOfProviderIds,
            new { org_id = scope.OrgId, project_id = scope.ProjectId, connection_id = scope.ConnectionId, provider_ids = ids },
            cancellationToken).ConfigureAwait(false);
        foreach (var row in rows)
        {
            found.TryAdd(row.ProviderId, row.Id);
        }

        return found;
    }

    private static Guid? ParentOf(Dictionary<string, Guid> parents, string? parentProviderId) =>
        parentProviderId is not null && parents.TryGetValue(parentProviderId, out var parentId) ? parentId : null;

    private async ValueTask<bool> WouldCloseLoopAsync(ImportScope scope, Guid childId, Guid proposedParent, CancellationToken cancellationToken) =>
        await db.ScalarAsync<bool>(
            TrackerImportSql.WouldCloseLoop,
            new { org_id = scope.OrgId, project_id = scope.ProjectId, child_id = childId, proposed_parent = proposedParent },
            cancellationToken).ConfigureAwait(false);
}
