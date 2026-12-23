using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Notifications.Delivery;

/// <summary>
/// The platform-wide list of addresses no mail goes to. The database holds only an HMAC of each address under the
/// deployment pepper. The statements here run outside any tenant; the send path asks on its own transaction.
/// </summary>
internal sealed class EmailSuppressions(IOptions<NotificationOptions> options, NpgsqlDataSource dataSource)
{
    internal const string IsSuppressedSql = "select evidgate_resolve.email_is_suppressed(@address_hash)";

    private const string RecordSql =
        "select evidgate_resolve.email_suppression_record(@address_hash, @reason, @event_id, @payload_hash)";

    private readonly byte[]? _key = NotificationSecretFormats.Pepper(options.Value.SuppressionPepper);

    /// <summary>False without a usable pepper; a caller then sends nothing.</summary>
    internal bool CanHash => _key is not null;

    /// <summary>The stored form of one address, the same for every spelling of its case.</summary>
    /// <exception cref="InvalidOperationException">No pepper is configured.</exception>
    internal byte[] HashAddress(string address)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);

        return HMACSHA256.HashData(
            _key ?? throw new InvalidOperationException("no suppression pepper is configured"),
            Encoding.UTF8.GetBytes(address.Trim().ToLowerInvariant()));
    }

    internal async Task<bool> IsSuppressedAsync(string address, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(IsSuppressedSql);
        command.Parameters.Add(new NpgsqlParameter("address_hash", NpgsqlDbType.Bytea) { Value = HashAddress(address) });

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    /// <summary>Records one provider event: <c>recorded</c>, <c>duplicate</c> or <c>conflict</c>.</summary>
    internal async Task<string> RecordAsync(
        string address,
        string reason,
        string eventId,
        byte[] payloadHash,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(RecordSql);
        command.Parameters.Add(new NpgsqlParameter("address_hash", NpgsqlDbType.Bytea) { Value = HashAddress(address) });
        command.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = reason });
        command.Parameters.Add(new NpgsqlParameter("event_id", NpgsqlDbType.Text) { Value = eventId });
        command.Parameters.Add(new NpgsqlParameter("payload_hash", NpgsqlDbType.Bytea) { Value = payloadHash });

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string
            ?? throw new InvalidOperationException("email_suppression_record answered nothing");
    }
}
