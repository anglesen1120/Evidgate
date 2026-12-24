using Evidgate.BuildingBlocks.Persistence.Tasks;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>
/// The sweep's two reads, run as the sweep role through the definer migration 0191 grants to
/// <c>evidgate_worker_sched</c> alone: the database clock at fire start and the scripts behind the oldest pins
/// not looked at since then.
/// </summary>
/// <param name="sweep">The sweep-role connection source.</param>
internal sealed class ScriptStabilitySweepStore(IWorkerSchedDataSource sweep)
{
    /// <summary>The database clock now, which the fire uses as its <c>before</c> bound.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<DateTimeOffset> ClockAsync(CancellationToken cancellationToken)
    {
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("select clock_timestamp()", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return await reader.GetFieldValueAsync<DateTimeOffset>(0, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One batch of scripts with pending pins checked before <paramref name="before"/>, oldest first.</summary>
    /// <param name="before">The fire's start instant.</param>
    /// <param name="limit">The batch bound; the definer clamps it to 5 000.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<IReadOnlyList<ScriptStabilityDue>> DueAsync(
        DateTimeOffset before, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "select org_id, project_id, script_id from evidgate.script_stability_due(@before, @limit)",
            connection);
        command.Parameters.AddWithValue("before", NpgsqlDbType.TimestampTz, before);
        command.Parameters.AddWithValue("limit", limit);

        var due = new List<ScriptStabilityDue>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            due.Add(new ScriptStabilityDue(
                await reader.GetFieldValueAsync<Guid>(0, cancellationToken).ConfigureAwait(false),
                await reader.GetFieldValueAsync<Guid>(1, cancellationToken).ConfigureAwait(false),
                await reader.GetFieldValueAsync<Guid>(2, cancellationToken).ConfigureAwait(false)));
        }

        return due;
    }
}
