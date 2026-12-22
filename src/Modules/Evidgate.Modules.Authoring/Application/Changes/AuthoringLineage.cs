using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;

namespace Evidgate.Modules.Authoring.Application.Changes;

/// <summary>The two <c>checklist_item_lineage.relation</c> values a merge and a split write.</summary>
internal static class AuthoringLineageRelations
{
    /// <summary>Source → survivor of a merge.</summary>
    internal const string MergedInto = "merged_into";

    /// <summary>Original → new item of a split.</summary>
    internal const string SplitFrom = "split_from";
}

/// <summary>
/// The bounded text a structural change records as the row's own reason: the ids make it unique per action, and the
/// 500-character bound of <c>authoring_version.reason</c> is kept by construction (a UUID is 36 characters).
/// </summary>
internal static class AuthoringLineageReasons
{
    /// <summary>The reason a moved case's version row carries.</summary>
    /// <param name="sourceId">The item the case left.</param>
    internal static string MergedFrom(Guid sourceId) =>
        string.Create(CultureInfo.InvariantCulture, $"merged from {sourceId:D}");

    /// <summary>The reason a merged source's soft-delete version row carries.</summary>
    /// <param name="survivorId">The surviving item.</param>
    internal static string MergedInto(Guid survivorId) =>
        string.Create(CultureInfo.InvariantCulture, $"merged into {survivorId:D}");

    /// <summary>
    /// The reason a split original's soft-delete version row carries: the first new item and a count of the rest,
    /// never an enumeration of every id.
    /// </summary>
    /// <param name="firstNewId">The first new item.</param>
    /// <param name="totalNewItems">How many new items the split created, at least one.</param>
    internal static string SplitInto(Guid firstNewId, int totalNewItems) =>
        totalNewItems > 1
            ? string.Create(CultureInfo.InvariantCulture, $"split into {firstNewId:D} (+{totalNewItems - 1} more)")
            : string.Create(CultureInfo.InvariantCulture, $"split into {firstNewId:D}");
}

/// <summary>One lineage row an apply is about to write, before the batch id is spelled in SQL.</summary>
/// <param name="Id">The row id.</param>
/// <param name="FromItemId">The item that disappeared or was split.</param>
/// <param name="ToItemId">The survivor or the new item.</param>
/// <param name="Relation"><see cref="AuthoringLineageRelations"/>.</param>
/// <param name="ChangeId">The selected change that caused it.</param>
internal sealed record PendingLineageRow(Guid Id, Guid FromItemId, Guid ToItemId, string Relation, Guid ChangeId);

/// <summary>
/// The stored-payload read of the structural changes: the queue route already validated the document, so a payload
/// that no longer parses is a stored-value fault and refuses the batch instead of guessing.
/// </summary>
internal static class AuthoringStoredPayload
{
    /// <summary>Re-reads one stored payload through the queue-side reader.</summary>
    /// <param name="row">The locked change row.</param>
    internal static AuthoringChangePayload Read(AuthoringChangeRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        try
        {
            using var document = JsonDocument.Parse(row.Payload);
            var (payload, refusal) = AuthoringChangePayloadReader.Read(row.ChangeType, row.TargetId, document.RootElement);

            if (refusal is not null || payload is null)
            {
                throw Corrupt(row);
            }

            return payload;
        }
        catch (JsonException)
        {
            throw Corrupt(row);
        }
    }

    private static InvalidOperationException Corrupt(AuthoringChangeRow row) => new(
        string.Create(CultureInfo.InvariantCulture, $"authoring change {row.Id:D} has an unreadable payload"));
}

/// <summary>The reads and the one write the merge/split apply adds to the shared apply statements.</summary>
internal static class AuthoringLineageReader
{
    /// <summary>The node of each named item, unlocked: an item never changes node.</summary>
    /// <param name="db">The tenant-bound database of the open command scope.</param>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project from the route.</param>
    /// <param name="itemIds">The split originals.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal static Task<IReadOnlyList<AuthoringItemNodeRow>> ItemNodesAsync(
        ITenantDb db,
        Guid orgId,
        Guid projectId,
        IReadOnlyList<Guid> itemIds,
        CancellationToken cancellationToken) =>
        db.QueryAsync<AuthoringItemNodeRow>(
            AuthoringLineageSql.ItemNodes,
            new { org_id = orgId, project_id = projectId, ids = itemIds.ToArray() },
            cancellationToken);

    /// <summary>Takes a <c>for share</c> lock on each node a split creates items under, in id order.</summary>
    /// <param name="db">The tenant-bound database of the open command scope.</param>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project from the route.</param>
    /// <param name="nodeIds">The nodes, deduplicated.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal static Task LockNodesSharedAsync(
        ITenantDb db,
        Guid orgId,
        Guid projectId,
        IReadOnlyList<Guid> nodeIds,
        CancellationToken cancellationToken) =>
        db.QueryAsync<Guid>(
            AuthoringLineageSql.LockNodesShared,
            new { org_id = orgId, project_id = projectId, ids = nodeIds.ToArray() },
            cancellationToken);

    /// <summary>
    /// Locks every live case under a merge source or split original in one statement ordered by id, after the item
    /// locks and before any write.
    /// </summary>
    /// <param name="db">The tenant-bound database of the open command scope.</param>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project from the route.</param>
    /// <param name="itemIds">The items whose live cases are about to move.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal static Task<IReadOnlyList<AuthoringLockedCaseRow>> LockLiveCasesAsync(
        ITenantDb db,
        Guid orgId,
        Guid projectId,
        IReadOnlyList<Guid> itemIds,
        CancellationToken cancellationToken) =>
        db.QueryAsync<AuthoringLockedCaseRow>(
            AuthoringLineageSql.LockLiveCases,
            new { org_id = orgId, project_id = projectId, ids = itemIds.ToArray() },
            cancellationToken);

    /// <summary>Inserts every lineage row of the apply in one batched statement.</summary>
    /// <param name="db">The tenant-bound database of the open command scope.</param>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project from the route.</param>
    /// <param name="batchId">The batch of the call.</param>
    /// <param name="rows">The rows to write.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal static Task<int> InsertAsync(
        ITenantDb db,
        Guid orgId,
        Guid projectId,
        Guid batchId,
        IReadOnlyList<PendingLineageRow> rows,
        CancellationToken cancellationToken) =>
        db.ExecuteAsync(
            AuthoringLineageSql.InsertLineage,
            new
            {
                org_id = orgId,
                project_id = projectId,
                batch_id = batchId,
                rows = JsonSerializer.Serialize(rows.Select(row => new
                {
                    id = row.Id,
                    from_item_id = row.FromItemId,
                    to_item_id = row.ToItemId,
                    relation = row.Relation,
                    change_id = row.ChangeId,
                })),
            },
            cancellationToken);
}
