using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Domain.Changes;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Npgsql;

namespace Evidgate.Modules.Authoring.Application.Changes;

/// <summary>
/// The pure-read half of the apply: every lock and precondition, in the order two appliers must share — change rows,
/// sibling groups and nodes of split originals, items, then the live cases about to move.
/// </summary>
internal sealed partial class ApplyAuthoringChangesCommandHandler
{
    /// <summary>Nothing here writes, so a refusal leaves the transaction exactly as it opened.</summary>
    /// <param name="command">The command.</param>
    /// <param name="admitted">The admitted request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The prepared apply, or the refusal to answer.</returns>
    private async ValueTask<(PreparedAuthoringApply? Prepared, Error? Error)> PrepareAsync(
        ApplyAuthoringChangesCommand command,
        AdmittedApply admitted,
        CancellationToken cancellationToken)
    {
        try
        {
            var (changes, selectionRefusal) = await LockSelectionAsync(command, admitted.OrgId, cancellationToken)
                .ConfigureAwait(false);
            if (selectionRefusal is not null || changes is null)
            {
                return (null, selectionRefusal);
            }

            var plan = AuthoringChangePlanning.Plan(changes, admitted.BatchReason);
            var originalNodes = await LockSplitNodesAsync(command.ProjectId, admitted.OrgId, plan, cancellationToken)
                .ConfigureAwait(false);

            var (retiredItems, staleRefusal) = await LockItemsAsync(command.ProjectId, admitted, plan, cancellationToken)
                .ConfigureAwait(false);
            if (staleRefusal is not null)
            {
                return (null, staleRefusal);
            }

            var cases = await LockMovingCasesAsync(command.ProjectId, admitted.OrgId, plan, cancellationToken)
                .ConfigureAwait(false);
            var caseItems = cases.ToDictionary(row => row.Id, row => row.ItemId);
            if (CaseRefusal(command.ChangeIds, plan, caseItems) is { } caseRefusal)
            {
                return (null, caseRefusal);
            }

            if (RetiredRefusal(command.ChangeIds, plan, cases, retiredItems) is { } retiredRefusal)
            {
                return (null, retiredRefusal);
            }

            if (plan.DeleteTargets.Count > 0
                && await AuthoringChangeApplyReader
                    .FirstLiveCaseAsync(db, admitted.OrgId, command.ProjectId, plan.DeleteTargets, cancellationToken)
                    .ConfigureAwait(false) is { } busyItem)
            {
                return (null, AuthoringChangeApplyRules.ItemHasCases(busyItem));
            }

            return (new PreparedAuthoringApply(plan, originalNodes, caseItems), null);
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return (null, AuthoringErrors.Unavailable());
        }
    }

    /// <summary>Locks the selected change rows and refuses a selection that is not wholly pending.</summary>
    private async ValueTask<(IReadOnlyList<AuthoringChangeRow>? Changes, Error? Error)> LockSelectionAsync(
        ApplyAuthoringChangesCommand command,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);

        var changes = await AuthoringChangeApplyReader
            .LockChangesAsync(db, orgId, command.ProjectId, command.ChangeIds, cancellationToken)
            .ConfigureAwait(false);

        if (changes.Count != command.ChangeIds.Count)
        {
            return (null, AuthoringErrors.NotFound("no pending change with that id is visible in this project"));
        }

        return NotPendingIndex(changes, command.ChangeIds) is var pendingIndex and >= 0
            ? (null, AuthoringChangeApplyRules.ChangeNotPending(pendingIndex))
            : (changes, null);
    }

    /// <summary>
    /// Takes the sibling-group lock and a share lock on each split original's node before any item lock, so a concurrent
    /// renumber serialises with the new items' <c>max + 1</c> positions. An item's node never changes.
    /// </summary>
    /// <returns>Each split original's node.</returns>
    private async ValueTask<IReadOnlyDictionary<Guid, Guid>> LockSplitNodesAsync(
        Guid projectId,
        Guid orgId,
        AuthoringChangePlan plan,
        CancellationToken cancellationToken)
    {
        if (plan.Splits.Count == 0)
        {
            return new Dictionary<Guid, Guid>();
        }

        var originalIds = plan.Splits.Select(split => split.OriginalId).ToArray();
        var originalNodes = (await AuthoringLineageReader.ItemNodesAsync(db, orgId, projectId, originalIds, cancellationToken)
            .ConfigureAwait(false)).ToDictionary(row => row.Id, row => row.NodeId);
        var nodeIds = originalNodes.Values.Distinct().OrderBy(id => id).ToArray();

        foreach (var nodeId in nodeIds)
        {
            await AuthoringLockGuard
                .LockSiblingGroupAsync(db, projectId, nodeId, AuthoringLockGuard.SiblingGroup.ChecklistItem, cancellationToken)
                .ConfigureAwait(false);
        }

        await AuthoringLineageReader.LockNodesSharedAsync(db, orgId, projectId, nodeIds, cancellationToken)
            .ConfigureAwait(false);
        return originalNodes;
    }

    /// <summary>
    /// Locks the affected items and refuses a stale selection. The item stamps come first: a moved item must answer
    /// `target_changed` naming it, which the tag can never do.
    /// </summary>
    /// <returns>The locked items that are retired, or the refusal.</returns>
    private async ValueTask<(IReadOnlySet<Guid> Retired, Error? Error)> LockItemsAsync(
        Guid projectId,
        AdmittedApply admitted,
        AuthoringChangePlan plan,
        CancellationToken cancellationToken)
    {
        var items = await AuthoringChangeApplyReader
            .LockItemsAsync(db, admitted.OrgId, projectId, plan.AffectedItemIds, cancellationToken)
            .ConfigureAwait(false);

        var retired = items
            .Where(item => string.Equals(item.State, ChecklistItemStateMachine.Retired, StringComparison.Ordinal))
            .Select(item => item.Id)
            .ToHashSet();

        if (AffectedRefusal(plan, items) is { } affectedRefusal)
        {
            return (retired, affectedRefusal);
        }

        return string.Equals(admitted.Tag, AuthoringChangeApplyRules.BatchEtag(items), StringComparison.Ordinal)
            ? (retired, null)
            : (retired, AuthoringChangeApplyRules.BatchStale());
    }

    /// <summary>Locks, in one statement sorted by id, every live case a merge source or split original will move.</summary>
    /// <returns>The locked cases.</returns>
    private async ValueTask<IReadOnlyList<AuthoringLockedCaseRow>> LockMovingCasesAsync(
        Guid projectId,
        Guid orgId,
        AuthoringChangePlan plan,
        CancellationToken cancellationToken)
    {
        var sources = plan.Merges
            .SelectMany(merge => merge.Sources)
            .Concat(plan.Splits.Select(split => split.OriginalId))
            .Distinct()
            .OrderBy(id => id)
            .ToArray();
        if (sources.Length == 0)
        {
            return [];
        }

        return await AuthoringLineageReader.LockLiveCasesAsync(db, orgId, projectId, sources, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>A split assignment naming a case that is no longer a live child of the original refuses the batch.</summary>
    private static Error? CaseRefusal(
        IReadOnlyList<Guid> changeIds,
        AuthoringChangePlan plan,
        Dictionary<Guid, Guid> caseItems)
    {
        foreach (var split in plan.Splits)
        {
            foreach (var assignment in split.Assignments)
            {
                if (!caseItems.TryGetValue(assignment.CaseId, out var itemId) || itemId != split.OriginalId)
                {
                    return AuthoringChangeApplyRules.AssignedCaseGone(Position(changeIds, split.ChangeId));
                }
            }
        }

        return null;
    }

    /// <summary>
    /// A move the writer would refuse, named by its change before any write: a retired case under an emptied item, or a
    /// retired survivor that would take one.
    /// </summary>
    private static Error? RetiredRefusal(
        IReadOnlyList<Guid> changeIds,
        AuthoringChangePlan plan,
        IReadOnlyList<AuthoringLockedCaseRow> cases,
        IReadOnlySet<Guid> retiredItems)
    {
        var byItem = cases.ToLookup(row => row.ItemId);

        bool Retired(Guid itemId) => byItem[itemId]
            .Any(row => string.Equals(row.State, ManualTestCaseStateMachine.Retired, StringComparison.Ordinal));

        foreach (var merge in plan.Merges)
        {
            if (merge.Sources.Any(Retired)
                || (retiredItems.Contains(merge.SurvivorId) && merge.Sources.Any(byItem.Contains)))
            {
                return AuthoringChangeApplyRules.TargetRetired(Position(changeIds, merge.ChangeId));
            }
        }

        foreach (var split in plan.Splits)
        {
            if (Retired(split.OriginalId))
            {
                return AuthoringChangeApplyRules.TargetRetired(Position(changeIds, split.ChangeId));
            }
        }

        return null;
    }

    /// <summary>The change's position in the caller's selection, which the refusal path names.</summary>
    private static int Position(IReadOnlyList<Guid> changeIds, Guid changeId)
    {
        var position = 0;
        while (position < changeIds.Count && changeIds[position] != changeId)
        {
            position++;
        }

        return position;
    }

    /// <summary>
    /// The first selected change that is not <c>pending</c>, by the caller's own order, or -1. The row was locked before
    /// this read, so a competing applier that committed first is seen here and answered as the documented conflict.
    /// </summary>
    /// <param name="rows">The locked change rows.</param>
    /// <param name="changeIds">The caller's selection.</param>
    private static int NotPendingIndex(IReadOnlyList<AuthoringChangeRow> rows, IReadOnlyList<Guid> changeIds)
    {
        var byId = rows.ToDictionary(row => row.Id);
        var pending = AuthoringChangeStates.WireName(AuthoringChangeState.Pending);

        for (var index = 0; index < changeIds.Count; index++)
        {
            if (byId.TryGetValue(changeIds[index], out var row)
                && !string.Equals(row.State, pending, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// The first affected item that is gone, soft-deleted or no longer at the version the change was stamped with.
    /// </summary>
    /// <param name="plan">The plan of the selection.</param>
    /// <param name="items">The locked affected items.</param>
    private static Error? AffectedRefusal(AuthoringChangePlan plan, IReadOnlyList<AuthoringAffectedItemRow> items)
    {
        var byId = items.ToDictionary(item => item.Id);

        foreach (var change in plan.Changes)
        {
            foreach (var (itemId, stamped) in change.Affected)
            {
                if (!byId.TryGetValue(itemId, out var item) || item.DeletedAt is not null)
                {
                    return AuthoringChangeApplyRules.TargetDeleted(itemId);
                }

                if (item.Version != stamped)
                {
                    return AuthoringChangeApplyRules.TargetChanged(itemId);
                }
            }
        }

        return null;
    }
}

/// <summary>The request facts the apply holds before it locks anything.</summary>
/// <param name="OrgId">The organization of the open scope.</param>
/// <param name="Actor">The caller's membership.</param>
/// <param name="Tag">The presented batch ETag, unquoted.</param>
/// <param name="BatchReason">The accepted batch reason, or null.</param>
internal sealed record AdmittedApply(Guid OrgId, Guid Actor, string Tag, string? BatchReason);

/// <summary>What the writes of one batch produced.</summary>
/// <param name="Versions">One entry per written entity.</param>
/// <param name="Lineage">The lineage rows of its merges and splits.</param>
internal sealed record WrittenApply(
    IReadOnlyList<AppliedAuthoringVersionDto> Versions,
    IReadOnlyList<AppliedAuthoringLineageDto> Lineage);
