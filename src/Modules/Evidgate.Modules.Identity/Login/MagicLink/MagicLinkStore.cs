using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Identity.Login.MagicLink;

/// <summary>One <c>magic_link_issue</c> answer: the outcome, and the recipient and locale only when a link was issued.</summary>
/// <param name="Outcome"><c>issued</c>, <c>throttled</c>, <c>busy</c>, <c>ineligible</c> or <c>ambiguous</c>.</param>
/// <param name="Recipient">The stored address, only when <see cref="Outcome"/> is <c>issued</c>.</param>
/// <param name="PreferredLocale">The stored locale, only when <see cref="Outcome"/> is <c>issued</c>.</param>
internal sealed record MagicLinkIssueOutcome(string Outcome, string? Recipient, string? PreferredLocale)
{
    /// <summary>Reveals the outcome only, never the recipient.</summary>
    public override string ToString() => Outcome;
}

/// <summary>One <c>magic_link_consume</c> answer: the outcome and the account on <c>ok</c>.</summary>
/// <param name="Outcome"><c>ok</c>, <c>wrong_browser</c>, <c>gone</c>, <c>no_membership</c> or <c>account_disabled</c>.</param>
/// <param name="UserId">The account the challenge belongs to, only when <see cref="Outcome"/> is <c>ok</c>.</param>
internal sealed record MagicLinkConsumeOutcome(string Outcome, Guid? UserId);

/// <summary>
/// The two <c>evidgate_resolve</c> functions of migration 0167 on the app-role data source: one statement for a
/// request (throttle, eligibility, challenge insert and audit together) and one for a verification (conditional
/// consume). Nothing here logs; the address, token and browser secret reach the database only as HMACs.
/// </summary>
/// <param name="dataSource">The app-role <see cref="NpgsqlDataSource"/>.</param>
internal sealed class MagicLinkStore(NpgsqlDataSource dataSource)
{
    private const string IssueSql =
        "select outcome, recipient, preferred_locale from evidgate_resolve.magic_link_issue("
        + "@email, @email_hmac, @challenge_id, @token_hmac, @browser_hmac, @pepper_version, @limit, "
        + "@window_seconds, @lifetime_seconds, @request_id, @trace_id)";

    private const string ConsumeSql =
        "select outcome, user_id from evidgate_resolve.magic_link_consume(@token_hmac, @browser_hmac)";

    /// <summary>Issues one request: same statement for a known and an unknown address.</summary>
    /// <param name="email">The normalised address (never logged).</param>
    /// <param name="emailHmac">HMAC of the address under the address purpose.</param>
    /// <param name="challengeId">The challenge id to insert if eligible.</param>
    /// <param name="tokenHmac">HMAC of the link token.</param>
    /// <param name="browserHmac">HMAC of the browser secret.</param>
    /// <param name="pepperVersion">The pepper version stored beside every hash.</param>
    /// <param name="limit">Per-address limit in the window.</param>
    /// <param name="windowSeconds">Length of the per-address throttle window.</param>
    /// <param name="lifetimeSeconds">Challenge lifetime from now.</param>
    /// <param name="requestId">The request id for the audit rows, or null.</param>
    /// <param name="traceId">The trace id for the audit rows, or null.</param>
    /// <param name="cancellationToken">Request abort.</param>
    public async ValueTask<MagicLinkIssueOutcome> IssueAsync(
        string email,
        byte[] emailHmac,
        Guid challengeId,
        byte[] tokenHmac,
        byte[] browserHmac,
        int pepperVersion,
        int limit,
        int windowSeconds,
        int lifetimeSeconds,
        string? requestId,
        string? traceId,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(IssueSql);
        command.Parameters.Add(new NpgsqlParameter("email", NpgsqlDbType.Text) { Value = email });
        AddHash(command, "email_hmac", emailHmac);
        command.Parameters.AddWithValue("challenge_id", challengeId);
        AddHash(command, "token_hmac", tokenHmac);
        AddHash(command, "browser_hmac", browserHmac);
        command.Parameters.AddWithValue("pepper_version", pepperVersion);
        command.Parameters.AddWithValue("limit", limit);
        command.Parameters.AddWithValue("window_seconds", windowSeconds);
        command.Parameters.AddWithValue("lifetime_seconds", lifetimeSeconds);
        AddNullableText(command, "request_id", requestId);
        AddNullableText(command, "trace_id", traceId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("magic_link_issue answered no row");
        }

        return new MagicLinkIssueOutcome(
            reader.GetString(0),
            await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(1),
            await reader.IsDBNullAsync(2, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(2));
    }

    /// <summary>Consumes one challenge with its token and browser secret hashes.</summary>
    /// <param name="tokenHmac">HMAC of the presented token.</param>
    /// <param name="browserHmac">HMAC of the presented browser secret (the cookie value, or empty when absent).</param>
    /// <param name="cancellationToken">Request abort.</param>
    public async ValueTask<MagicLinkConsumeOutcome> ConsumeAsync(
        byte[] tokenHmac,
        byte[] browserHmac,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(ConsumeSql);
        AddHash(command, "token_hmac", tokenHmac);
        AddHash(command, "browser_hmac", browserHmac);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("magic_link_consume answered no row");
        }

        return new MagicLinkConsumeOutcome(
            reader.GetString(0),
            await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false) ? null : reader.GetGuid(1));
    }

    /// <summary>Whether the database could not answer: a server or transport error, or a timeout the caller did not cause.</summary>
    internal static bool IsFault(Exception exception, CancellationToken cancellationToken) =>
        exception is NpgsqlException or TimeoutException
        || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private static void AddHash(NpgsqlCommand command, string name, byte[] value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Bytea) { Value = value });

    // Explicit text type: an absent request or trace id is a legal DBNull the definer nulls.
    private static void AddNullableText(NpgsqlCommand command, string name, string? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text)
        {
            Value = (object?)value ?? DBNull.Value,
        });
}
