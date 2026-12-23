using System.Security.Cryptography;
using System.Text;
using Npgsql;
using NpgsqlTypes;
using Shouldly;
using Xunit;

namespace Persistence.IntegrationTests;

/// <summary>
/// Shared seams for the platform-settings database tests: every statement runs against the real
/// migrations through <see cref="PostgresPersistenceFixture"/>. Operators and staff sessions are seeded
/// by the owner; the staff definers are exercised as <c>evidgate_operator_auth</c>, the consumer reads
/// as <c>evidgate_app</c> and the retire sweep as <c>evidgate_worker_sched</c>.
/// </summary>
internal static class PlatformSettingsTestSupport
{
    internal const string Issuer = "https://accounts.google.com";

    internal static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static byte[] Hash() => RandomNumberGenerator.GetBytes(32);

    internal static string HashOf(string values) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(values)));

    /// <summary>The stored values shape: a fields object and a slot-to-version-id secrets object.</summary>
    internal static string Values(string fieldsJson = """{"max_lifetime_days":30}""", string secrets = "{}") =>
        $$"""{"fields":{{fieldsJson}},"secrets":{{secrets}}}""";

    internal static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Token);
        return connection;
    }

    /// <summary>Creates an enabled operator and returns its id (the owner runs the manage definer).</summary>
    internal static async Task<Guid> AddOperatorAsync(NpgsqlConnection owner)
    {
        var subject = "settings-staff-" + Guid.NewGuid().ToString("N");
        await using var command = owner.CreateCommand();
        command.CommandText =
            "select operator_id from evidgate.platform_operator_manage('add', @issuer, @subject, @actor)";
        command.Parameters.AddWithValue("issuer", Issuer);
        command.Parameters.AddWithValue("subject", subject);
        command.Parameters.AddWithValue("actor", Guid.CreateVersion7());
        return (Guid)(await command.ExecuteScalarAsync(Token))!;
    }

    /// <summary>
    /// Seeds a staff session directly for the operator. <paramref name="signInAge"/> backdates
    /// <c>created_at</c> (the fifteen-minute rule); <paramref name="live"/> false leaves it idle-expired.
    /// A <paramref name="transaction"/> makes <c>now()</c> the transaction's, so a test can ask about the age
    /// to the second.
    /// </summary>
    internal static async Task<byte[]> AddSessionAsync(
        NpgsqlConnection owner,
        Guid operatorId,
        TimeSpan signInAge,
        bool live = true,
        NpgsqlTransaction? transaction = null)
    {
        var hash = Hash();
        await using var command = owner.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            insert into public.platform_operator_session
                (operator_id, token_hash, created_at, last_seen_at, idle_expires_at, absolute_expires_at)
            values (@operator, @hash, now() - @age, now() - @age, @idle, now() + interval '8 hours')
            """;
        command.Parameters.AddWithValue("operator", operatorId);
        command.Parameters.AddWithValue("hash", hash);
        command.Parameters.Add(new NpgsqlParameter("age", NpgsqlDbType.Interval) { Value = signInAge });
        command.Parameters.Add(new NpgsqlParameter("idle", NpgsqlDbType.TimestampTz)
        {
            Value = live ? DateTimeOffset.UtcNow.AddMinutes(30) : DateTimeOffset.UtcNow.AddMinutes(-1),
        });
        await command.ExecuteNonQueryAsync(Token);
        return hash;
    }

    internal static Task<string> BootstrapAsync(
        NpgsqlConnection connection,
        byte[][] hashes,
        string group,
        string values,
        NpgsqlTransaction? transaction = null)
    {
        return ScalarAsync<string>(
            connection,
            "select evidgate.platform_setting_bootstrap(@hashes, @group, @schema, @values, @hash, @request)",
            transaction,
            ("hashes", hashes),
            ("group", group),
            ("schema", 1),
            ("values", values),
            ("hash", HashOf(values)),
            ("request", "req-" + Guid.NewGuid().ToString("N")[..12]));
    }

    internal static Task<string> StageAsync(
        NpgsqlConnection connection,
        byte[][] hashes,
        string group,
        string slot,
        Guid versionId,
        byte[] ciphertext,
        NpgsqlTransaction? transaction = null)
    {
        return ScalarAsync<string>(
            connection,
            "select evidgate.platform_secret_stage(@hashes, @group, @slot, @id, @cipher)",
            transaction,
            ("hashes", hashes),
            ("group", group),
            ("slot", slot),
            ("id", versionId),
            ("cipher", ciphertext));
    }

    internal static async Task<(string Outcome, Guid? RevisionId)> PublishAsync(
        NpgsqlConnection connection,
        byte[][] hashes,
        string group,
        Guid? expectedRevision,
        Guid revisionId,
        string values,
        NpgsqlTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "select outcome, revision_id from evidgate.platform_setting_publish("
            + "@hashes, @group, @expected, @revision, @schema, @values, @hash, @request)";
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        command.Parameters.AddWithValue("group", group);
        command.Parameters.Add(new NpgsqlParameter("expected", NpgsqlDbType.Uuid)
        {
            Value = expectedRevision.HasValue ? expectedRevision.Value : DBNull.Value,
        });
        command.Parameters.AddWithValue("revision", revisionId);
        command.Parameters.AddWithValue("schema", 1);
        command.Parameters.Add(new NpgsqlParameter("values", NpgsqlDbType.Jsonb) { Value = values });
        command.Parameters.AddWithValue("hash", HashOf(values));
        command.Parameters.AddWithValue("request", "req-" + Guid.NewGuid().ToString("N")[..12]);
        await using var reader = await command.ExecuteReaderAsync(Token);
        (await reader.ReadAsync(Token)).ShouldBeTrue("publish always answers one row");
        return (
            reader.GetString(0),
            await reader.IsDBNullAsync(1, Token) ? null : reader.GetGuid(1));
    }

    internal static Task<int> RetireAsync(NpgsqlConnection connection, int limit) =>
        ScalarAsync<int>(connection, "select evidgate.platform_secret_retire_unused(@limit)", null, ("limit", limit));

    internal static async Task<int> ExecuteAsync(
        NpgsqlConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        AddParameters(command, parameters);

        return await command.ExecuteNonQueryAsync(Token);
    }

    internal static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection,
        string sql,
        NpgsqlTransaction? transaction,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        AddParameters(command, parameters);

        var result = await command.ExecuteScalarAsync(Token);
        return result is null or DBNull ? default! : (T)result;
    }

    /// <summary>Runs one statement on a fresh autocommit boundary and returns the server error it raises.</summary>
    internal static async Task<PostgresException> ErrorAsync(
        NpgsqlConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        AddParameters(command, parameters);

        return await Should.ThrowAsync<PostgresException>(
            async () => await command.ExecuteNonQueryAsync(Token));
    }

    private static void AddParameters(
        NpgsqlCommand command, (string Name, object? Value)[] parameters)
    {
        foreach (var (name, value) in parameters)
        {
            if (string.Equals(name, "values", StringComparison.Ordinal))
            {
                command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Jsonb)
                {
                    Value = value ?? DBNull.Value,
                });
            }
            else if (value is byte[][] hashes)
            {
                command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Bytea)
                {
                    Value = hashes,
                });
            }
            else
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }
        }
    }

    /// <summary>Counts rows of a table in the public schema for the owner.</summary>
    internal static Task<long> CountAsync(NpgsqlConnection connection, string table, string? where = null)
    {
        var sql = $"select count(*) from {table}" + (where is null ? string.Empty : " where " + where);
        return ScalarAsync<long>(connection, sql, null);
    }

    /// <summary>Counts text/json cells (any public table) whose cast text contains the marker.</summary>
    internal static async Task<long> ScanTextAsync(NpgsqlConnection superuser, string marker)
    {
        const string sql = """
            select count(*)
              from (
                select (xpath('/row/c/text()', query_to_xml(
                    format('select count(*) as c from %I.%I where %I::text ilike %L',
                           c.table_schema, c.table_name, c.column_name, @pattern),
                    false, false, '')))[1]::text::bigint as hits
                  from information_schema.columns c
                  join information_schema.tables t
                    on t.table_schema = c.table_schema and t.table_name = c.table_name
                 where c.table_schema = 'public'
                   and t.table_type = 'BASE TABLE'
                   and c.data_type in ('text', 'character varying', 'jsonb', 'json')
              ) s
             where s.hits > 0
            """;
        return await ScalarAsync<long>(superuser, sql, null, ("pattern", "%" + marker + "%"));
    }

    /// <summary>Counts bytea cells (any public table but the one allowed) holding the ciphertext bytes.</summary>
    internal static async Task<long> ScanByteaAsync(
        NpgsqlConnection superuser, string cipherHex, string? allowedTable)
    {
        var allowed = allowedTable is null ? string.Empty : $"and c.table_name <> '{allowedTable}'";
        var sql = $"""
            select count(*)
              from (
                select (xpath('/row/c/text()', query_to_xml(
                    format('select count(*) as c from %I.%I where position(decode(''{cipherHex}'', ''hex'') in %I) > 0',
                           c.table_schema, c.table_name, c.column_name),
                    false, false, '')))[1]::text::bigint as hits
                  from information_schema.columns c
                  join information_schema.tables t
                    on t.table_schema = c.table_schema and t.table_name = c.table_name
                 where c.table_schema = 'public'
                   and t.table_type = 'BASE TABLE'
                   and c.data_type = 'bytea'
                   {allowed}
              ) s
             where s.hits > 0
            """;
        return await ScalarAsync<long>(superuser, sql, null);
    }

    /// <summary>Polls until the probe answers true or the deadline passes.</summary>
    internal static async Task<bool> WaitUntilAsync(Func<Task<bool>> probe, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await probe())
            {
                return true;
            }

            await Task.Delay(25, Token);
        }

        return await probe();
    }
}
