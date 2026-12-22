using Evidgate.BuildingBlocks.Persistence.Tasks;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// The platform sweep's two reads, run as the sweep role through the definers migration 0143 grants to
/// <c>evidgate_worker_sched</c> alone; the app role has no EXECUTE on either.
/// </summary>
/// <param name="sweep">The sweep-role connection source.</param>
internal sealed class TrackerSyncSweepStore(IWorkerSchedDataSource sweep)
{
    /// <summary>One keyset page of the connections whose next sync is due, in due order.</summary>
    public async Task<IReadOnlyList<TrackerSyncDue>> DueAsync(
        DateTimeOffset? afterAt, Guid? afterId, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(TrackerSyncRequestSql.Due, connection);
        command.Parameters.AddWithValue("after_at", NpgsqlDbType.TimestampTz, (object?)afterAt ?? DBNull.Value);
        command.Parameters.AddWithValue("after_id", NpgsqlDbType.Uuid, (object?)afterId ?? DBNull.Value);
        command.Parameters.AddWithValue("limit", limit);

        var due = new List<TrackerSyncDue>(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var dueAt = await reader.GetFieldValueAsync<DateTimeOffset>(3, cancellationToken).ConfigureAwait(false);
            due.Add(new TrackerSyncDue(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), dueAt));
        }

        return due;
    }

    /// <summary>Deletes up to <paramref name="limit"/> consent states a day past expiry; answers how many were removed.</summary>
    public async Task<int> ConsentSweepAsync(int limit, CancellationToken cancellationToken)
    {
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(TrackerSyncRequestSql.ConsentSweep, connection);
        command.Parameters.AddWithValue("limit", limit);

        return Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            System.Globalization.CultureInfo.InvariantCulture);
    }
}
