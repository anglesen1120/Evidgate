using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Identity.Operators.Settings;

/// <summary>A group's stored current revision.</summary>
internal sealed record StoredSettings(
    SettingsRevisionHead Head, int SchemaVersion, JsonElement Values, IReadOnlyDictionary<string, DateTimeOffset> Rotated);

/// <summary>A revision ready to publish.</summary>
internal sealed record SettingsPublication(
    Guid Expected, Guid Id, int SchemaVersion, string Values, string Hash);

/// <summary>The database's answer to a publish; the last three are set only when it published.</summary>
internal sealed record SettingsPublishOutcome(
    string Outcome, Guid? RevisionId, long? Seq, DateTimeOffset? CreatedAt, Guid? ActorId);

/// <summary>
/// The staff-side statements. All run as the staff session credential, and the database derives the operator from
/// the live session, never from an argument.
/// </summary>
internal sealed class PlatformSettingsStore(OperatorSessionStore sessions)
{
    internal async Task<StoredSettings?> ViewAsync(byte[][] hashes, string group, CancellationToken cancellationToken)
    {
        await using var command = Command(
            "select revision_id, seq, schema_version, new_values, actor_type, actor_id, request_id, created_at, "
            + "secret_rotated from evidgate.platform_setting_view(@hashes, @group)",
            hashes,
            group);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var head = new SettingsRevisionHead(
            reader.GetGuid(0),
            reader.GetInt64(1),
            reader.GetString(4),
            await reader.IsDBNullAsync(5, cancellationToken).ConfigureAwait(false) ? null : reader.GetGuid(5),
            await reader.IsDBNullAsync(6, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(6),
            await reader.GetFieldValueAsync<DateTimeOffset>(7, cancellationToken).ConfigureAwait(false));
        using var rotated = JsonDocument.Parse(reader.GetString(8));

        return new StoredSettings(
            head,
            reader.GetInt32(2),
            Parse(reader.GetString(3)),
            rotated.RootElement.EnumerateObject()
                .ToDictionary(slot => slot.Name, slot => slot.Value.GetDateTimeOffset(), StringComparer.Ordinal));
    }

    internal async Task<List<SettingsHistoryItem>> HistoryAsync(
        byte[][] hashes, string group, Guid? beforeId, int limit, CancellationToken cancellationToken)
    {
        await using var command = Command(
            "select revision_id, seq, predecessor_id, schema_version, previous_values, new_values, previous_hash, "
            + "new_hash, changed_secrets, actor_type, actor_id, request_id, created_at "
            + "from evidgate.platform_setting_history(@hashes, @group, @before, @limit)",
            hashes,
            group);
        command.Parameters.Add(new NpgsqlParameter<Guid?>("before", beforeId));
        command.Parameters.AddWithValue("limit", limit);

        var rows = new List<SettingsHistoryItem>(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(await ReadRevisionAsync(reader, cancellationToken).ConfigureAwait(false));
        }

        return rows;
    }

    private static async Task<SettingsHistoryItem> ReadRevisionAsync(
        NpgsqlDataReader reader, CancellationToken cancellationToken)
    {
        async Task<T> Value<T>(int column) =>
            await reader.GetFieldValueAsync<T>(column, cancellationToken).ConfigureAwait(false);

        async Task<bool> Missing(int column) =>
            await reader.IsDBNullAsync(column, cancellationToken).ConfigureAwait(false);

        return new SettingsHistoryItem(
            reader.GetGuid(0),
            reader.GetInt64(1),
            await Missing(2).ConfigureAwait(false) ? null : reader.GetGuid(2),
            reader.GetInt32(3),
            await Missing(4).ConfigureAwait(false) ? null : Parse(reader.GetString(4)).GetProperty("fields"),
            Parse(reader.GetString(5)).GetProperty("fields"),
            await Missing(6).ConfigureAwait(false) ? null : reader.GetString(6),
            reader.GetString(7),
            await Value<string[]>(8).ConfigureAwait(false),
            reader.GetString(9),
            await Missing(10).ConfigureAwait(false) ? null : reader.GetGuid(10),
            await Missing(11).ConfigureAwait(false) ? null : reader.GetString(11),
            await Value<DateTimeOffset>(12).ConfigureAwait(false));
    }

    /// <summary>Creates the group's first revision unless it already has one; returns the database's outcome.</summary>
    internal async Task<string> BootstrapAsync(
        byte[][] hashes,
        string group,
        int schemaVersion,
        string values,
        string hash,
        CancellationToken cancellationToken)
    {
        await using var command = Command(
            "select evidgate.platform_setting_bootstrap(@hashes, @group, @schema, @values, @hash, @request_id)",
            hashes,
            group);
        command.Parameters.AddWithValue("schema", schemaVersion);
        command.Parameters.AddWithValue("values", NpgsqlDbType.Jsonb, values);
        command.Parameters.AddWithValue("hash", hash);
        command.Parameters.Add(new NpgsqlParameter<string?>("request_id", SupportRequestIds.RequestId));

        return await OutcomeAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether the presented session's sign-in is recent enough to write a secret.</summary>
    internal async Task<bool> SignedInRecentlyAsync(byte[][] hashes, CancellationToken cancellationToken)
    {
        await using var command = sessions.DataSource.CreateCommand(
            "select evidgate.operator_signed_in_recently(@hashes)");
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    /// <summary>Stores one staged secret version; returns the database's outcome.</summary>
    internal async Task<string> StageAsync(
        byte[][] hashes,
        string group,
        string slot,
        Guid versionId,
        byte[] ciphertext,
        CancellationToken cancellationToken)
    {
        await using var command = Command(
            "select evidgate.platform_secret_stage(@hashes, @group, @slot, @version, @ciphertext)", hashes, group);
        command.Parameters.AddWithValue("slot", slot);
        command.Parameters.AddWithValue("version", versionId);
        command.Parameters.AddWithValue("ciphertext", ciphertext);

        return await OutcomeAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Publishes; returns the database's outcome and the revision it names.</summary>
    internal async Task<SettingsPublishOutcome> PublishAsync(
        byte[][] hashes, string group, SettingsPublication publication, CancellationToken cancellationToken)
    {
        await using var command = Command(
            "select outcome, revision_id, seq, created_at, actor_id from evidgate.platform_setting_publish("
            + "@hashes, @group, @expected, @revision, @schema, @values, @hash, @request_id)",
            hashes,
            group);
        command.Parameters.AddWithValue("expected", publication.Expected);
        command.Parameters.AddWithValue("revision", publication.Id);
        command.Parameters.AddWithValue("schema", publication.SchemaVersion);
        command.Parameters.AddWithValue("values", NpgsqlDbType.Jsonb, publication.Values);
        command.Parameters.AddWithValue("hash", publication.Hash);
        command.Parameters.Add(new NpgsqlParameter<string?>("request_id", SupportRequestIds.RequestId));

        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException("platform_setting_publish answered no row");
            }

            async Task<T?> Value<T>(int column)
                where T : struct =>
                await reader.IsDBNullAsync(column, cancellationToken).ConfigureAwait(false)
                    ? null
                    : await reader.GetFieldValueAsync<T>(column, cancellationToken).ConfigureAwait(false);

            return new SettingsPublishOutcome(
                reader.GetString(0),
                await Value<Guid>(1).ConfigureAwait(false),
                await Value<long>(2).ConfigureAwait(false),
                await Value<DateTimeOffset>(3).ConfigureAwait(false),
                await Value<Guid>(4).ConfigureAwait(false));
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new AuditBusyException(exception);
        }
    }

    private static async Task<string> OutcomeAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        try
        {
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string
                ?? throw new InvalidOperationException("the platform settings function answered nothing");
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new AuditBusyException(exception);
        }
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private NpgsqlCommand Command(string sql, byte[][] hashes, string group)
    {
        var command = sessions.DataSource.CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        command.Parameters.AddWithValue("group", group);
        return command;
    }
}
