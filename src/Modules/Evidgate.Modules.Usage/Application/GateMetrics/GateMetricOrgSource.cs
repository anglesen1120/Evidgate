using Evidgate.BuildingBlocks.Persistence.Tasks;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Usage.Application.GateMetrics;

/// <summary>Keyset pages of the org ids a gate has to read.</summary>
internal interface IGateMetricOrgSource
{
    /// <summary>Lists the next page of org ids with in-window authoring activity after <paramref name="after"/>, in id order.</summary>
    Task<IReadOnlyList<Guid>> ListAsync(
        DateOnly windowStart,
        DateOnly windowEnd,
        Guid? after,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Lists the next page of org ids with a script approved in the window. An approval alone is not authoring
    /// activity, so this list is not a subset of <see cref="ListAsync"/>.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListScriptOrgsAsync(
        DateOnly windowStart,
        DateOnly windowEnd,
        Guid? after,
        int limit,
        CancellationToken cancellationToken);
}

/// <summary>Reads the org ids through the sweep role's definer; org ids only, never a business row.</summary>
internal sealed class GateMetricOrgSource(IWorkerSchedDataSource sweep) : IGateMetricOrgSource
{
    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> ListAsync(
        DateOnly windowStart,
        DateOnly windowEnd,
        Guid? after,
        int limit,
        CancellationToken cancellationToken) =>
        PageAsync(
            "select evidgate.gate_metric_org_ids(@from, @to, @after, @limit)",
            windowStart, windowEnd, after, limit, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> ListScriptOrgsAsync(
        DateOnly windowStart,
        DateOnly windowEnd,
        Guid? after,
        int limit,
        CancellationToken cancellationToken) =>
        PageAsync(
            "select evidgate.gate_metric_script_org_ids(@from, @to, @after, @limit)",
            windowStart, windowEnd, after, limit, cancellationToken);

    private async Task<IReadOnlyList<Guid>> PageAsync(
        string sql,
        DateOnly windowStart,
        DateOnly windowEnd,
        Guid? after,
        int limit,
        CancellationToken cancellationToken)
    {
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);

        command.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.Date) { Value = windowStart });
        command.Parameters.Add(new NpgsqlParameter("to", NpgsqlDbType.Date) { Value = windowEnd });
        command.Parameters.Add(new NpgsqlParameter("after", NpgsqlDbType.Uuid) { Value = (object?)after ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = limit });

        var orgs = new List<Guid>(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            orgs.Add(reader.GetGuid(0));
        }

        return orgs;
    }
}
