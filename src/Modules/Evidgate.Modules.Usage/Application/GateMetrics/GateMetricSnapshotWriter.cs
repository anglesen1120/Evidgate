using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Usage.Application.GateMetrics;

/// <summary>Writes one snapshot set through the sweep role's definer.</summary>
internal interface IGateMetricSnapshotWriter
{
    /// <summary>
    /// Inserts the whole set in one statement and returns the number of rows inserted. The definer stamps
    /// <c>recorded_by</c> and <c>computed_at</c>; the caller supplies ids and counts only.
    /// </summary>
    Task<int> WriteAsync(IReadOnlyList<GateMetricSnapshotWriteRow> rows, CancellationToken cancellationToken);
}

/// <summary>
/// The job's only write path. The JSON payload goes through one definer call so a fire is atomic, and
/// <c>recorded_by</c> is never a caller value.
/// </summary>
internal sealed class GateMetricSnapshotWriter(IWorkerSchedDataSource sweep) : IGateMetricSnapshotWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <inheritdoc />
    public async Task<int> WriteAsync(
        IReadOnlyList<GateMetricSnapshotWriteRow> rows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            throw new ArgumentException("at least one snapshot row is required", nameof(rows));
        }

        var json = JsonSerializer.Serialize(rows, JsonOptions);
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "select evidgate.record_gate_metric_snapshot(@rows)",
            connection);
        command.Parameters.Add(new NpgsqlParameter("rows", NpgsqlDbType.Jsonb) { Value = json });

        var inserted = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(inserted, CultureInfo.InvariantCulture);
    }
}
