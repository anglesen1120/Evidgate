using System.Security.Cryptography;
using Evidgate.Testing;
using Npgsql;
using NpgsqlTypes;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators;

/// <summary>
/// Shared seams of the 0154 staff-identity database suite: every statement runs against the real
/// migration through <see cref="DatabaseFixture"/>. Arranging rows and calling the platform-operator
/// definer uses the owner connection; staff sessions are exercised as <c>evidgate_operator_auth</c>,
/// the narrow role that holds EXECUTE on the four session functions and no table privilege.
/// </summary>
public abstract class DatabaseOperatorAuthTestBase(
    DatabaseFixture fixture,
    DatabaseIsolation isolation = DatabaseIsolation.Shared)
    : TenantTest(fixture, isolation)
{
    protected const string Issuer = "https://accounts.google.com";

    protected static string UniqueSubject() => "staff-" + Guid.NewGuid().ToString("N");

    protected static byte[] TokenHash() => RandomNumberGenerator.GetBytes(32);

    protected static Guid Actor() => Guid.CreateVersion7();

    protected async Task<NpgsqlConnection> OpenOwnerAsync() => await OpenAsync(Fixture.OwnerConnectionString);

    protected async Task<NpgsqlConnection> OpenAuthAsync() => await OpenAsync(Fixture.OperatorAuthConnectionString);

    protected static async Task<NpgsqlConnection> OpenRoleAsync(string connectionString) => await OpenAsync(connectionString);

    protected async Task<Guid> AddOperatorAsync(string issuer, string subject, Guid? actor = null)
    {
        await using var owner = await OpenOwnerAsync();
        var row = (await ManageAsync(owner, "add", issuer, subject, actor ?? Actor())).Single();
        row.OperatorId.ShouldNotBe(Guid.Empty);
        row.State.ShouldBe("enabled");
        return row.OperatorId;
    }

    protected static async Task<OperatorOpenResult> OpenSessionAsync(
        NpgsqlConnection connection,
        string issuer,
        string subject,
        byte[] hash,
        byte[][]? previous = null,
        NpgsqlTransaction? transaction = null)
    {
        const string sql =
            "select outcome, operator_id, session_id, idle_expires_at, absolute_expires_at "
            + "from evidgate.operator_session_open(@issuer, @subject, @hash, @previous)";
        await using var command = Command(
            connection,
            sql,
            transaction,
            ("issuer", (object?)(issuer)),
            ("subject", (object?)(subject)),
            ("hash", (object?)(hash)),
            ("previous", (object?)(previous ?? [])));
        await using var reader = await command.ExecuteReaderAsync(Token);
        (await reader.ReadAsync(Token)).ShouldBeTrue("operator_session_open always answers one row");
        return new OperatorOpenResult(
            reader.GetString(0),
            await reader.IsDBNullAsync(1, Token) ? null : reader.GetGuid(1),
            await reader.IsDBNullAsync(2, Token) ? null : reader.GetGuid(2),
            await reader.IsDBNullAsync(3, Token) ? null : await reader.GetFieldValueAsync<DateTimeOffset>(3, Token),
            await reader.IsDBNullAsync(4, Token) ? null : await reader.GetFieldValueAsync<DateTimeOffset>(4, Token));
    }

    protected static async Task<OperatorUseRow?> UseSessionAsync(
        NpgsqlConnection connection,
        byte[] hash,
        NpgsqlTransaction? transaction = null)
    {
        const string sql =
            "select operator_id, session_id, idle_expires_at, absolute_expires_at "
            + "from evidgate.operator_session_use(@hashes)";
        await using var command = Command(connection, sql, transaction, ("hashes", (object?)(new[] { hash })));
        await using var reader = await command.ExecuteReaderAsync(Token);
        if (!await reader.ReadAsync(Token))
        {
            return null;
        }

        return new OperatorUseRow(
            reader.GetGuid(0),
            reader.GetGuid(1),
            await reader.GetFieldValueAsync<DateTimeOffset>(2, Token),
            await reader.GetFieldValueAsync<DateTimeOffset>(3, Token));
    }

    protected static async Task<bool> SignOutAsync(NpgsqlConnection connection, params byte[][] hashes)
    {
        await using var command = Command(
            connection,
            "select evidgate.operator_session_sign_out(@hashes)",
            null,
            ("hashes", (object?)(hashes)));
        return (bool)(await command.ExecuteScalarAsync(Token))!;
    }

    protected static async Task<bool> RefuseSignInAsync(
        NpgsqlConnection connection,
        string issuer,
        string subject,
        string reason)
    {
        await using var command = Command(
            connection,
            "select evidgate.operator_sign_in_refused(@issuer, @subject, @reason)",
            null,
            ("issuer", (object?)(issuer)),
            ("subject", (object?)(subject)),
            ("reason", (object?)(reason)));
        return (bool)(await command.ExecuteScalarAsync(Token))!;
    }

    protected static async Task<IReadOnlyList<OperatorManageRow>> ManageAsync(
        NpgsqlConnection connection,
        string action,
        string? issuer,
        string? subject,
        Guid? actor,
        NpgsqlTransaction? transaction = null)
    {
        const string sql =
            "select operator_id, issuer, subject, state, created_at, disabled_at "
            + "from evidgate.platform_operator_manage("
            + "@action::text, @issuer::text, @subject::text, @actor::uuid)";
        await using var command = Command(
            connection,
            sql,
            transaction,
            ("action", (object?)(action)),
            ("issuer", (object?)(issuer)),
            ("subject", (object?)(subject)),
            ("actor", (object?)(actor)));
        await using var reader = await command.ExecuteReaderAsync(Token);
        var rows = new List<OperatorManageRow>();
        while (await reader.ReadAsync(Token))
        {
            rows.Add(new OperatorManageRow(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                await reader.GetFieldValueAsync<DateTimeOffset>(4, Token),
                await reader.IsDBNullAsync(5, Token) ? null : await reader.GetFieldValueAsync<DateTimeOffset>(5, Token)));
        }

        return rows;
    }

    protected static async Task<Guid> InsertSessionAsync(
        NpgsqlConnection owner,
        Guid operatorId,
        byte[] hash,
        DateTimeOffset? idleExpiresAt = null,
        DateTimeOffset? absoluteExpiresAt = null)
    {
        const string sql =
            """
            insert into public.platform_operator_session
                (operator_id, token_hash, idle_expires_at, absolute_expires_at)
            values (@operator_id, @hash,
                    coalesce(@idle::timestamptz, now() + interval '30 minutes'),
                    coalesce(@absolute::timestamptz, now() + interval '8 hours'))
            returning id
            """;
        return await ScalarAsync<Guid>(
            owner,
            sql,
            null,
            ("operator_id", (object?)(operatorId)),
            ("hash", (object?)(hash)),
            ("idle", (object?)(idleExpiresAt)),
            ("absolute", (object?)(absoluteExpiresAt)));
    }

    protected static async Task<string?> SessionStateAsync(NpgsqlConnection owner, byte[] hash) =>
        await ScalarAsync<string?>(
            owner,
            "select coalesce(revoke_reason, case when revoked_at is null then 'live' end) "
            + "from public.platform_operator_session where token_hash = @hash",
            null,
            ("hash", (object?)(hash)));

    protected static async Task<long> AuditCountAsync(
        NpgsqlConnection owner,
        Guid operatorId,
        string? action = null) =>
        await ScalarAsync<long>(
            owner,
            "select count(*) from public.platform_operator_audit "
            + "where operator_id = @operator_id "
            + "and (@action::text is null or action = @action::text)",
            null,
            ("operator_id", (object?)(operatorId)),
            ("action", (object?)(action)));

    protected static async Task<long> SessionCountAsync(
        NpgsqlConnection owner,
        string issuer,
        string subject,
        bool? liveOnly = null) =>
        await ScalarAsync<long>(
            owner,
            """
            select count(*)
              from public.platform_operator_session s
              join public.platform_operator o on o.id = s.operator_id
             where o.issuer = @issuer and o.subject = @subject
               and (@live::boolean is null or (s.revoked_at is null) = @live::boolean)
            """,
            null,
            ("issuer", (object?)(issuer)),
            ("subject", (object?)(subject)),
            ("live", (object?)(liveOnly)));

    /// <summary>Runs a statement that must fail and rolls the transaction back; each refusal gets its own transaction.</summary>
    protected static async Task<PostgresException> ExpectFailureAsync(
        NpgsqlConnection connection,
        string sql,
        params (string Name, object? Value)[] args)
    {
        await using var transaction = await connection.BeginTransactionAsync(Token);
        try
        {
            await using var command = Command(connection, sql, transaction, args);
            return await Should.ThrowAsync<PostgresException>(
                () => command.ExecuteNonQueryAsync(Token));
        }
        finally
        {
            await transaction.RollbackAsync(Token);
        }
    }

    /// <summary>Runs one call inside a transaction that names tenant <paramref name="orgId"/>; every guard must refuse it.</summary>
    protected static async Task<PostgresException> ExpectTenantTransactionFailureAsync(
        NpgsqlConnection connection,
        Guid orgId,
        string sql,
        params (string Name, object? Value)[] args)
    {
        await using var transaction = await connection.BeginTransactionAsync(Token);
        try
        {
            await ExecuteAsync(
                connection,
                "select set_config('evidgate.org_id', @org, true)",
                transaction,
                ("org", orgId.ToString()));
            await using var command = Command(connection, sql, transaction, args);
            return await Should.ThrowAsync<PostgresException>(
                () => command.ExecuteNonQueryAsync(Token));
        }
        finally
        {
            await transaction.RollbackAsync(Token);
        }
    }

    protected static async Task<int> ExecuteAsync(
        NpgsqlConnection connection,
        string sql,
        NpgsqlTransaction? transaction = null,
        params (string Name, object? Value)[] args)
    {
        await using var command = Command(connection, sql, transaction, args);
        return await command.ExecuteNonQueryAsync(Token);
    }

    protected static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection,
        string sql,
        NpgsqlTransaction? transaction = null,
        params (string Name, object? Value)[] args)
    {
        await using var command = Command(connection, sql, transaction, args);
        var value = await command.ExecuteScalarAsync(Token);
        return value is null or DBNull ? default! : (T)value;
    }

    protected static async Task<IReadOnlyList<string>> ColumnAsync(
        NpgsqlConnection connection,
        string sql,
        params (string Name, object? Value)[] args)
    {
        await using var command = Command(connection, sql, null, args);
        await using var reader = await command.ExecuteReaderAsync(Token);
        var rows = new List<string>();
        while (await reader.ReadAsync(Token))
        {
            rows.Add(await reader.IsDBNullAsync(0, Token) ? "null" : reader.GetValue(0).ToString()!);
        }

        return rows;
    }

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Token);
        return connection;
    }

    private static NpgsqlCommand Command(
        NpgsqlConnection connection,
        string sql,
        NpgsqlTransaction? transaction,
        params (string Name, object? Value)[] args)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        foreach (var (name, value) in args)
        {
            NpgsqlParameter parameter = value switch
            {
                byte[][] hashes => new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes },
                byte[] hash => new NpgsqlParameter(name, NpgsqlDbType.Bytea) { Value = hash },
                null => new NpgsqlParameter(name, NpgsqlDbType.Unknown) { Value = DBNull.Value },
                _ => new NpgsqlParameter(name, value),
            };
            command.Parameters.Add(parameter);
        }

        return command;
    }
}

/// <summary>One row of <c>evidgate.platform_operator_manage</c>.</summary>
public sealed record OperatorManageRow(
    Guid OperatorId,
    string Issuer,
    string Subject,
    string State,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DisabledAt);

/// <summary>One row of <c>evidgate.operator_session_open</c>; only <c>opened</c> carries a session.</summary>
public sealed record OperatorOpenResult(
    string Outcome,
    Guid? OperatorId,
    Guid? SessionId,
    DateTimeOffset? IdleExpiresAt,
    DateTimeOffset? AbsoluteExpiresAt);

/// <summary>One row of <c>evidgate.operator_session_use</c>.</summary>
public sealed record OperatorUseRow(
    Guid OperatorId,
    Guid SessionId,
    DateTimeOffset IdleExpiresAt,
    DateTimeOffset AbsoluteExpiresAt);
