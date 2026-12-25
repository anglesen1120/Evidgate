using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Ingestion.Application;
using Evidgate.Modules.Ingestion.Contracts;

namespace Evidgate.Modules.Ingestion.Infrastructure.Persistence;

/// <summary>
/// Reads the metering source of an accepted batch: the row's own accepted count and its commit instant, never a value
/// carried by the task payload. The read runs on the ambient tenant scope, so another org's batch is not a row at all.
/// </summary>
internal sealed class MeterEventBatchStore(ITenantDb db) : IMeterEventBatchReader
{
    private const string ReadSql = """
        select run_id as "RunId", accepted as "Accepted", created_at as "CreatedAt"
        from public.event_batch
        where org_id = @org_id and id = @id
        """;

    // The row comparison is what the partial index on (org_id, created_at, id) where accepted > 0 serves in order.
    internal const string ListAcceptedSql = """
        select id as "Id", created_at as "CreatedAt"
        from public.event_batch
        where org_id = @org_id
          and accepted > 0
          and (created_at, id) > (@after_created_at, @after_id)
          and created_at < @created_before
        order by created_at, id
        limit @limit
        """;

    /// <inheritdoc />
    public Task<MeterEventBatch?> ReadAsync(
        Guid orgId,
        Guid batchId,
        CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<MeterEventBatch>(
            ReadSql,
            new { org_id = orgId, id = batchId },
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<AcceptedBatchRow>> ListAcceptedAsync(
        Guid orgId,
        AcceptedBatchCursor after,
        DateTimeOffset createdBefore,
        int limit,
        CancellationToken cancellationToken) =>
        db.QueryAsync<AcceptedBatchRow>(
            ListAcceptedSql,
            new
            {
                org_id = orgId,
                after_created_at = after.CreatedAt,
                after_id = after.Id,
                created_before = createdBefore,
                limit,
            },
            cancellationToken);
}
