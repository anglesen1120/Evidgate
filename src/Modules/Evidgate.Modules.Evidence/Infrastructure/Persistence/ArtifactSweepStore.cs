using Evidgate.BuildingBlocks.Persistence.Tasks;
using Npgsql;

namespace Evidgate.Modules.Evidence.Infrastructure.Persistence;

/// <summary>What one metadata purge call found.</summary>
/// <param name="Removed">Rows removed, or that would be removed by a dry run.</param>
/// <param name="Referenced">Expired rows kept because another record names them.</param>
internal sealed record MetadataPurge(int Removed, int Referenced);

/// <summary>
/// The two owner functions of migration 0153, on the sweep role's connection: which tenants to visit, and the removal
/// of expired metadata rows that the application role has no right to delete.
/// </summary>
internal sealed class ArtifactSweepStore(IWorkerSchedDataSource dataSource)
{
    public async Task<IReadOnlyList<Guid>> ListOrgsAsync(Guid? after, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("select * from evidgate.artifact_sweep_org_ids($1, $2)", connection);
        command.Parameters.Add(new NpgsqlParameter { Value = (object?)after ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid });
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });

        var orgs = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            orgs.Add(reader.GetGuid(0));
        }

        return orgs;
    }

    public async Task<MetadataPurge> PurgeMetadataAsync(
        Guid orgId,
        int defaultDays,
        DateTimeOffset asOf,
        int limit,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "select removed, referenced from evidgate.purge_artifact_metadata($1, $2, $3, $4, $5)",
            connection);
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = orgId });
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = defaultDays });
        command.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = asOf });
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });
        command.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = dryRun });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new MetadataPurge(reader.GetInt32(0), reader.GetInt32(1));
    }
}
