using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;

namespace Evidgate.Modules.Authoring.Application.Changes;

/// <summary>
/// The structural half of the apply: merge moves every live case of a source onto the survivor and then soft-deletes
/// the source; split creates the new items, moves the cases onto them and then soft-deletes the original. Cases move
/// first, so the writer's non-empty guard never sees one. Every write goes through <see cref="AuthoringVersionWriter"/>.
/// </summary>
internal sealed partial class ApplyAuthoringChangesCommandHandler
{
    /// <summary>Executes every merge and split of the selection and writes their lineage rows in one batch.</summary>
    /// <param name="run">The batch being written; its versions and lineage are appended to.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async ValueTask<Error?> ExecuteStructureAsync(StructureRun run, CancellationToken cancellationToken)
    {
        foreach (var merge in run.Prepared.Plan.Merges)
        {
            if (await ApplyMergeAsync(run, merge, cancellationToken).ConfigureAwait(false) is { } mergeError)
            {
                return mergeError;
            }
        }

        foreach (var split in run.Prepared.Plan.Splits)
        {
            if (await ApplySplitAsync(run, split, cancellationToken).ConfigureAwait(false) is { } splitError)
            {
                return splitError;
            }
        }

        if (run.SoftDeletes.Count == 0)
        {
            return null;
        }

        if (await AppendStructureAsync(run, run.SoftDeletes, context: null, cancellationToken).ConfigureAwait(false)
            is { } deleteError)
        {
            return deleteError;
        }

        var inserted = await AuthoringLineageReader
            .InsertAsync(db, run.OrgId, run.ProjectId, run.BatchId, run.Lineage, cancellationToken)
            .ConfigureAwait(false);
        return inserted == run.Lineage.Count
            ? null
            : AuthoringErrors.InvalidTransition("the lineage rows of this batch are out of step");
    }

    private async ValueTask<Error?> ApplyMergeAsync(StructureRun run, PlannedMerge merge, CancellationToken cancellationToken)
    {
        foreach (var source in merge.Sources)
        {
            var moveReason = AuthoringReasonText.Compose(AuthoringLineageReasons.MergedFrom(source), run.BatchReason);
            foreach (var caseId in run.CasesOf(source))
            {
                if (await MoveCaseAsync(run, caseId, merge.SurvivorId, moveReason, cancellationToken).ConfigureAwait(false)
                    is { } moveError)
                {
                    return moveError;
                }
            }

            run.Lineage.Add(new PendingLineageRow(
                Guid.CreateVersion7(), source, merge.SurvivorId, AuthoringLineageRelations.MergedInto, merge.ChangeId));
            run.SoftDeletes.Add(EntityChange.SoftDelete(
                AuthoringEntityKind.ChecklistItem,
                source,
                AuthoringReasonText.Compose(AuthoringLineageReasons.MergedInto(merge.SurvivorId), run.BatchReason)));
        }

        return null;
    }

    /// <summary>The original's cases go to their assigned new item, the first one by default.</summary>
    private async ValueTask<Error?> ApplySplitAsync(StructureRun run, PlannedSplit split, CancellationToken cancellationToken)
    {
        var (newIds, creates) = await PlanSplitItemsAsync(run, split, cancellationToken).ConfigureAwait(false);
        if (await AppendStructureAsync(run, creates, new AuthoringAppendContext { Reason = run.BatchReason }, cancellationToken)
                .ConfigureAwait(false) is { } createError)
        {
            return createError;
        }

        var assigned = split.Assignments.ToDictionary(assignment => assignment.CaseId, assignment => assignment.ItemIndex);
        foreach (var caseId in run.CasesOf(split.OriginalId))
        {
            var target = newIds[assigned.TryGetValue(caseId, out var index) ? index : 0];
            if (await MoveCaseAsync(run, caseId, target, run.BatchReason, cancellationToken).ConfigureAwait(false)
                is { } moveError)
            {
                return moveError;
            }
        }

        run.SoftDeletes.Add(EntityChange.SoftDelete(
            AuthoringEntityKind.ChecklistItem,
            split.OriginalId,
            AuthoringReasonText.Compose(AuthoringLineageReasons.SplitInto(newIds[0], newIds.Length), run.BatchReason)));
        return null;
    }

    /// <summary>The split's replacement items at the next positions of their node, with their lineage rows.</summary>
    private async ValueTask<(Guid[] Ids, List<EntityChange> Creates)> PlanSplitItemsAsync(
        StructureRun run,
        PlannedSplit split,
        CancellationToken cancellationToken)
    {
        var nodeId = run.Prepared.OriginalNodes[split.OriginalId];
        var start = await db
            .ScalarAsync<int?>(
                AuthoringChecklistReadSql.NextPosition,
                new { org_id = run.OrgId, project_id = run.ProjectId, node_id = nodeId },
                cancellationToken)
            .ConfigureAwait(false) ?? 0;

        var newIds = new Guid[split.NewItems.Count];
        var creates = new List<EntityChange>(split.NewItems.Count);
        for (var index = 0; index < split.NewItems.Count; index++)
        {
            var item = split.NewItems[index];
            newIds[index] = Guid.CreateVersion7();
            creates.Add(EntityChange.Create(
                AuthoringEntityKind.ChecklistItem,
                newIds[index],
                ChecklistItemFields.Content(
                    nodeId,
                    item.Title,
                    item.Description,
                    item.Priority ?? AuthoringPriorities.Medium,
                    ChecklistItemStateMachine.Active,
                    start + index)));
            run.Lineage.Add(new PendingLineageRow(
                Guid.CreateVersion7(), split.OriginalId, newIds[index], AuthoringLineageRelations.SplitFrom, split.ChangeId));
        }

        return (newIds, creates);
    }

    private async ValueTask<Error?> MoveCaseAsync(
        StructureRun run,
        Guid caseId,
        Guid toItemId,
        string? reason,
        CancellationToken cancellationToken)
    {
        var moved = await writer
            .MoveManualTestCaseAsync(
                run.OrgId, run.ProjectId, run.BatchId, run.Actor, caseId, toItemId, reason, null, cancellationToken)
            .ConfigureAwait(false);
        if (!moved.IsSuccess)
        {
            return moved.Error;
        }

        if (moved.Value!.Version is { } version)
        {
            run.Versions.Add(ToVersionDto(version));
        }

        return null;
    }

    private async ValueTask<Error?> AppendStructureAsync(
        StructureRun run,
        IReadOnlyList<EntityChange> changes,
        AuthoringAppendContext? context,
        CancellationToken cancellationToken)
    {
        var appended = await writer
            .AppendAsync(run.OrgId, run.ProjectId, run.BatchId, run.Actor, changes, context, cancellationToken)
            .ConfigureAwait(false);
        if (!appended.IsSuccess)
        {
            return appended.Error;
        }

        run.Versions.AddRange(appended.Value!.Versions.Select(ToVersionDto));
        return null;
    }

    /// <summary>The wire entry of one appended version.</summary>
    /// <param name="version">The written version.</param>
    private static AppliedAuthoringVersionDto ToVersionDto(AuthoringVersionRef version) =>
        new(AuthoringWireValues.EntityKindName(version.EntityKind), version.EntityId, version.VersionNo);
}

/// <summary>The state one batch's merge and split writes share.</summary>
/// <param name="OrgId">The organization of the open scope.</param>
/// <param name="ProjectId">The project.</param>
/// <param name="BatchId">The batch of this call.</param>
/// <param name="Actor">The caller's membership.</param>
/// <param name="BatchReason">The accepted batch reason, or null.</param>
/// <param name="Prepared">The locked plan and the locked live cases.</param>
internal sealed record StructureRun(
    Guid OrgId,
    Guid ProjectId,
    Guid BatchId,
    Guid Actor,
    string? BatchReason,
    PreparedAuthoringApply Prepared)
{
    /// <summary>The version entries the response lists.</summary>
    internal List<AppliedAuthoringVersionDto> Versions { get; } = [];

    /// <summary>The lineage rows to insert once their items are written.</summary>
    internal List<PendingLineageRow> Lineage { get; } = [];

    /// <summary>The items this batch empties and then soft-deletes.</summary>
    internal List<EntityChange> SoftDeletes { get; } = [];

    /// <summary>The locked live cases of one item, in id order.</summary>
    internal IEnumerable<Guid> CasesOf(Guid itemId) =>
        Prepared.CaseItems.Where(entry => entry.Value == itemId).Select(entry => entry.Key).Order();
}
