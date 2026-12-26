using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Agents;
using Microsoft.AspNetCore.Http;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>A new worker. The private key is answered here once and kept nowhere.</summary>
internal sealed record HostedWorkerCreated(
    Guid Id, string Name, string PrivateKey, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt)
{
    /// <summary>The generated record form would print the private key.</summary>
    public override string ToString() => nameof(HostedWorkerCreated);
}

/// <summary>A worker as the list shows it; no key material.</summary>
internal sealed record HostedWorkerView(
    Guid Id, string Name, string State, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt);

/// <summary>
/// The operator's create, list and revoke of Evidgate's hosted workers. The database derives the operator from the
/// live session, checks the sign-in age and records each change in the platform trail.
/// </summary>
internal sealed class HostedWorkerAdministration(OperatorSessions sessions, OperatorSessionStore store)
{
    /// <summary>The answer to a request whose session signed in too long ago.</summary>
    internal static readonly Error SignInRequired = Error.Denied(
        "sign_in_required",
        "managing hosted workers needs a sign-in from the last fifteen minutes; sign in again");

    internal async Task<Result<HostedWorkerCreated>> CreateAsync(
        HttpContext context, string name, int validHours, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<HostedWorkerCreated>(SupportGrantRequests.Unauthenticated);
        }

        var id = Guid.CreateVersion7();
        var pair = AgentKeyPair.Generate();
        await using var command = Command(
            "select outcome, created_at, expires_at from evidgate.hosted_worker_create_operator("
            + "@hashes, @id, @name, @public_key, @valid_hours, @request_id)",
            hashes);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("public_key", pair.PublicKey);
        command.Parameters.AddWithValue("valid_hours", validHours);
        command.Parameters.Add(new NpgsqlParameter<string?>("request_id", SupportRequestIds.RequestId));

        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException("hosted_worker_create_operator answered no row");
            }

            if (reader.GetString(0) is var outcome && outcome != "created")
            {
                return Result.Failure<HostedWorkerCreated>(Refusal(outcome));
            }

            return Result.Success(new HostedWorkerCreated(
                id,
                name,
                pair.PrivateKeyPem,
                await TimeAsync(reader, 1, cancellationToken).ConfigureAwait(false),
                await TimeAsync(reader, 2, cancellationToken).ConfigureAwait(false)));
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new AuditBusyException(exception);
        }
    }

    internal async Task<Result<IReadOnlyList<HostedWorkerView>>> ListAsync(
        HttpContext context, CancellationToken cancellationToken)
    {
        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<IReadOnlyList<HostedWorkerView>>(SupportGrantRequests.Unauthenticated);
        }

        await using var command = Command(
            "select outcome, id, name, state, created_at, expires_at, revoked_at "
            + "from evidgate.hosted_worker_list_operator(@hashes)",
            hashes);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        // The first row says whether the read was allowed.
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("hosted_worker_list_operator answered no row");
        }

        if (reader.GetString(0) is var outcome && outcome != "listed")
        {
            return Result.Failure<IReadOnlyList<HostedWorkerView>>(Refusal(outcome));
        }

        var workers = new List<HostedWorkerView>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            workers.Add(new HostedWorkerView(
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(3),
                await TimeAsync(reader, 4, cancellationToken).ConfigureAwait(false),
                await TimeAsync(reader, 5, cancellationToken).ConfigureAwait(false),
                await reader.IsDBNullAsync(6, cancellationToken).ConfigureAwait(false)
                    ? null
                    : await TimeAsync(reader, 6, cancellationToken).ConfigureAwait(false)));
        }

        return Result.Success<IReadOnlyList<HostedWorkerView>>(workers);
    }

    /// <summary>Revoking a revoked worker succeeds and changes nothing.</summary>
    internal async Task<Result<Guid>> RevokeAsync(HttpContext context, Guid workerId, CancellationToken cancellationToken)
    {
        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<Guid>(SupportGrantRequests.Unauthenticated);
        }

        await using var command = Command(
            "select evidgate.hosted_worker_revoke_operator(@hashes, @id, @request_id)", hashes);
        command.Parameters.AddWithValue("id", workerId);
        command.Parameters.Add(new NpgsqlParameter<string?>("request_id", SupportRequestIds.RequestId));

        try
        {
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) switch
            {
                "revoked" => Result.Success<Guid>(workerId),
                "not_found" => Result.Failure<Guid>(Error.NotFound("no such hosted worker")),
                string outcome => Result.Failure<Guid>(Refusal(outcome)),
                _ => throw new InvalidOperationException("hosted_worker_revoke_operator answered no value"),
            };
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new AuditBusyException(exception);
        }
    }

    private static Task<DateTimeOffset> TimeAsync(NpgsqlDataReader reader, int ordinal, CancellationToken cancellationToken) =>
        reader.GetFieldValueAsync<DateTimeOffset>(ordinal, cancellationToken);

    private static Error Refusal(string outcome) => outcome switch
    {
        "unauthenticated" => SupportGrantRequests.Unauthenticated,
        "sign_in_required" => SignInRequired,
        _ => throw new InvalidOperationException($"a hosted worker operator function answered '{outcome}'"),
    };

    private NpgsqlCommand Command(string sql, byte[][] hashes)
    {
        var command = store.DataSource.CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        return command;
    }
}
