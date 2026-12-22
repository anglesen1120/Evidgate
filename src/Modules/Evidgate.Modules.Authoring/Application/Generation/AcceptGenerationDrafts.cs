using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>Locks the drafts an accept names and builds the change that publishes each of them.</summary>
internal static class AcceptGenerationDrafts
{
    /// <summary>One locked live draft.</summary>
    /// <param name="State">The entity's state now.</param>
    /// <param name="Version">The entity's version now.</param>
    /// <param name="Publish">The change that publishes it: an item becomes active, a case approved.</param>
    internal sealed record LockedDraft(string State, int Version, EntityChange Publish);

    /// <summary>
    /// Locks the parents and then the drafts of one kind, each in id order, the order of a single edit. A deleted or
    /// foreign id has no entry.
    /// </summary>
    /// <param name="db">The tenant-scoped seam; the caller has set the transaction's lock timeout.</param>
    /// <param name="entityKind">The wire kind name, checklist item or manual test case.</param>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="ids">The draft ids.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal static async Task<Dictionary<Guid, LockedDraft>> LockAsync(
        ITenantDb db,
        string entityKind,
        Guid orgId,
        Guid projectId,
        Guid[] ids,
        CancellationToken cancellationToken)
    {
        var parameters = new { org_id = orgId, project_id = projectId, ids };
        if (string.Equals(
                entityKind,
                AuthoringWireValues.EntityKindName(AuthoringEntityKind.ManualTestCase),
                StringComparison.Ordinal))
        {
            await db.QueryAsync<Guid>(AuthoringGenerationAcceptSql.LockCaseParents, parameters, cancellationToken)
                .ConfigureAwait(false);
            var cases = await db
                .QueryAsync<ManualCaseRow>(AuthoringGenerationAcceptSql.LockCaseDrafts, parameters, cancellationToken)
                .ConfigureAwait(false);
            return cases.ToDictionary(row => row.CaseId, Case);
        }

        await db.QueryAsync<Guid>(AuthoringGenerationAcceptSql.LockDraftParents, parameters, cancellationToken)
            .ConfigureAwait(false);
        var items = await db
            .QueryAsync<ChecklistItemDto>(AuthoringGenerationAcceptSql.LockDrafts, parameters, cancellationToken)
            .ConfigureAwait(false);
        return items.ToDictionary(item => item.ItemId, Item);
    }

    private static LockedDraft Item(ChecklistItemDto item) => new(
        item.State,
        item.Version,
        EntityChange.Update(
            AuthoringEntityKind.ChecklistItem,
            item.ItemId,
            ChecklistItemFields.Content(item with { State = ChecklistItemStateMachine.Active })));

    private static LockedDraft Case(ManualCaseRow row) => new(
        row.State,
        row.Version,
        EntityChange.Update(
            AuthoringEntityKind.ManualTestCase,
            row.CaseId,
            JsonSerializer.SerializeToElement(AuthoringContent.ManualTestCase(
                row.ChecklistItemId,
                row.Code,
                row.Title,
                row.Description,
                row.Precondition,
                ManualCaseBody.ParseDocument(row.Steps),
                row.Priority,
                ManualTestCaseStateMachine.Approved))));
}
