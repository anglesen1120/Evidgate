using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Usage.Application.GateMetrics;

/// <summary>Reads stored snapshots through the app-role definer; no runtime role holds a table privilege.</summary>
internal sealed class GateMetricSnapshotReader(NpgsqlDataSource dataSource)
{
    private const string ReadSql =
        """
        select id, gate, metric, period_start, period_end, numerator, denominator, value,
               unavailable_reason, sample_counts, metric_version, computed_at, recorded_by
          from evidgate.read_gate_metric_snapshots(@gate, @metric, @from, @to, @latest, @after_ts, @after_id, @limit)
        """;

    /// <summary>Returns the rows matching <paramref name="query"/> in the definer's order.</summary>
    public async Task<IReadOnlyList<GateMetricSnapshotReadRow>> ReadAsync(
        GateMetricReadQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(ReadSql, connection);
        command.Parameters.Add(new NpgsqlParameter("gate", NpgsqlDbType.Text) { Value = (object?)query.Gate ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("metric", NpgsqlDbType.Text) { Value = (object?)query.Metric ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.Date) { Value = (object?)query.From ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("to", NpgsqlDbType.Date) { Value = (object?)query.To ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("latest", NpgsqlDbType.Boolean) { Value = query.LatestOnly });
        command.Parameters.Add(new NpgsqlParameter("after_ts", NpgsqlDbType.TimestampTz) { Value = (object?)query.AfterComputedAt ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("after_id", NpgsqlDbType.Uuid) { Value = (object?)query.AfterId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = query.Limit });

        var rows = new List<GateMetricSnapshotReadRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new GateMetricSnapshotReadRow(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                DateOnly.FromDateTime(reader.GetDateTime(3)),
                DateOnly.FromDateTime(reader.GetDateTime(4)),
                await reader.IsDBNullAsync(5, cancellationToken).ConfigureAwait(false) ? null : reader.GetDecimal(5),
                await reader.IsDBNullAsync(6, cancellationToken).ConfigureAwait(false) ? null : reader.GetDecimal(6),
                await reader.IsDBNullAsync(7, cancellationToken).ConfigureAwait(false) ? null : reader.GetDecimal(7),
                await reader.IsDBNullAsync(8, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(8),
                JsonSerializer.Deserialize<JsonElement>(reader.GetString(9)),
                reader.GetInt32(10),
                await reader.GetFieldValueAsync<DateTimeOffset>(11, cancellationToken).ConfigureAwait(false),
                reader.GetString(12)));
        }

        return rows;
    }
}
