using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>What a live staff session says about itself.</summary>
internal sealed record OperatorSession(Guid OperatorId, Guid SessionId, DateTimeOffset IdleExpiresAt, DateTimeOffset AbsoluteExpiresAt);

/// <summary>How a session open ended. <see cref="Session"/> is set exactly on <see cref="OperatorSignInOutcome.Opened"/>.</summary>
internal sealed record OperatorOpenResult(string Outcome, OperatorSession? Session);

/// <summary>The closed outcomes of <c>evidgate.operator_session_open</c>.</summary>
internal static class OperatorSignInOutcome
{
    internal const string Opened = "opened";

    internal const string Unknown = "unknown";

    internal const string Disabled = "disabled";
}

/// <summary>
/// The staff rows, reached only through functions the <c>evidgate_operator_auth</c> role may execute. It has its own
/// data source: the application credential cannot call any of them.
/// </summary>
internal sealed class OperatorSessionStore(IOptions<OperatorAuthOptions> options) : IAsyncDisposable
{
    private readonly Lazy<NpgsqlDataSource> _dataSource = new(
        () => new NpgsqlDataSourceBuilder(options.Value.ConnectionString).Build());

    /// <summary>The <c>evidgate_operator_auth</c> pool, shared by every staff-session function.</summary>
    internal NpgsqlDataSource DataSource => _dataSource.Value;

    /// <summary>Opens a session for a listed, enabled operator and ends the ones the browser presented.</summary>
    internal async Task<OperatorOpenResult> OpenAsync(
        string issuer, string subject, byte[] tokenHash, byte[][] previousHashes, CancellationToken cancellationToken)
    {
        await using var command = _dataSource.Value.CreateCommand(
            "select outcome, operator_id, session_id, idle_expires_at, absolute_expires_at "
            + "from evidgate.operator_session_open(@issuer, @subject, @hash, @previous)");
        command.Parameters.AddWithValue("issuer", issuer);
        command.Parameters.AddWithValue("subject", subject);
        command.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Bytea) { Value = tokenHash });
        command.Parameters.Add(Hashes("previous", previousHashes));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("operator_session_open answered no row");
        }

        var outcome = reader.GetString(0);

        return new OperatorOpenResult(
            outcome,
            outcome == OperatorSignInOutcome.Opened ? await ReadSessionAsync(reader, 1, cancellationToken).ConfigureAwait(false) : null);
    }

    /// <summary>The live session behind one of the hashes, its idle end slid forward; null when none opens anything.</summary>
    internal async Task<OperatorSession?> UseAsync(byte[][] tokenHashes, CancellationToken cancellationToken)
    {
        await using var command = _dataSource.Value.CreateCommand(
            "select operator_id, session_id, idle_expires_at, absolute_expires_at from evidgate.operator_session_use(@hashes)");
        command.Parameters.Add(Hashes("hashes", tokenHashes));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? await ReadSessionAsync(reader, 0, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>Whether that session's sign-in is recent enough to write a secret or set the platform switch.</summary>
    internal async Task<bool> SignedInRecentlyAsync(byte[][] tokenHashes, CancellationToken cancellationToken)
    {
        await using var command = _dataSource.Value.CreateCommand("select evidgate.operator_signed_in_recently(@hashes)");
        command.Parameters.Add(Hashes("hashes", tokenHashes));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    /// <summary>Revokes the session behind one of the hashes.</summary>
    internal async Task SignOutAsync(byte[][] tokenHashes, CancellationToken cancellationToken)
    {
        await using var command = _dataSource.Value.CreateCommand("select evidgate.operator_session_sign_out(@hashes)");
        command.Parameters.Add(Hashes("hashes", tokenHashes));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Records a sign-in refused after the token was verified; an unlisted subject is not written.</summary>
    internal async Task RecordRefusalAsync(string issuer, string subject, string reason, CancellationToken cancellationToken)
    {
        await using var command = _dataSource.Value.CreateCommand(
            "select evidgate.operator_sign_in_refused(@issuer, @subject, @reason)");
        command.Parameters.AddWithValue("issuer", issuer);
        command.Parameters.AddWithValue("subject", subject);
        command.Parameters.AddWithValue("reason", reason);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => _dataSource.IsValueCreated ? _dataSource.Value.DisposeAsync() : ValueTask.CompletedTask;

    private static NpgsqlParameter Hashes(string name, byte[][] hashes) =>
        new(name, NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes };

    private static async Task<OperatorSession> ReadSessionAsync(
        NpgsqlDataReader reader, int first, CancellationToken cancellationToken) =>
        new(
            reader.GetGuid(first),
            reader.GetGuid(first + 1),
            await reader.GetFieldValueAsync<DateTimeOffset>(first + 2, cancellationToken).ConfigureAwait(false),
            await reader.GetFieldValueAsync<DateTimeOffset>(first + 3, cancellationToken).ConfigureAwait(false));
}
