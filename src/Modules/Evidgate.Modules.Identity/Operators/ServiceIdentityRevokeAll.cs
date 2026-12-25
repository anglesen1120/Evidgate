using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>
/// The operator's cut-off of every agent identity of one organization. The database derives the operator from the
/// live session, checks the sign-in age, revokes the identities and writes both audit rows in one transaction, so a
/// repeat revokes nothing and leaves one more audit row with a count of 0.
/// </summary>
internal sealed class ServiceIdentityRevokeAll(OperatorSessions sessions, OperatorSessionStore store)
{
    /// <summary>The answer to a command whose session signed in too long ago.</summary>
    internal static readonly Error SignInRequired = Error.Denied(
        "sign_in_required",
        "cutting off an organization's agents needs a sign-in from the last fifteen minutes; sign in again");

    /// <summary>Revokes every live identity of <paramref name="orgId"/> and answers how many it revoked.</summary>
    internal async Task<Result<int>> RevokeAllAsync(
        HttpContext context, Guid orgId, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrEmpty(reason);

        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<int>(SupportGrantRequests.Unauthenticated);
        }

        try
        {
            return await ExecuteAsync(hashes, orgId, reason, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            // Rotation or creation holds the organization's lock; nothing was revoked and the command can be sent again.
            throw new AuditBusyException(exception);
        }
    }

    private async Task<Result<int>> ExecuteAsync(
        byte[][] hashes, Guid orgId, string reason, CancellationToken cancellationToken)
    {
        await using var command = store.DataSource.CreateCommand(
            "select outcome, revoked from evidgate.service_identity_revoke_all_operator("
            + "@hashes, @org_id, @reason, @request_id, @trace_id)");
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        command.Parameters.AddWithValue("org_id", orgId);
        command.Parameters.AddWithValue("reason", reason);
        command.Parameters.Add(new NpgsqlParameter<string?>("request_id", SupportRequestIds.RequestId));
        command.Parameters.Add(new NpgsqlParameter<string?>("trace_id", SupportRequestIds.TraceId));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("service_identity_revoke_all_operator answered no row");
        }

        return reader.GetString(0) switch
        {
            "revoked" => Result.Success<int>(reader.GetInt32(1)),
            "unauthenticated" => Result.Failure<int>(SupportGrantRequests.Unauthenticated),
            "sign_in_required" => Result.Failure<int>(SignInRequired),
            "not_found" => Result.Failure<int>(Error.NotFound("no such organization")),
            var other => throw new InvalidOperationException($"service_identity_revoke_all_operator answered '{other}'"),
        };
    }
}
