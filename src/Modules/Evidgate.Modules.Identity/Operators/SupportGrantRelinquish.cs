using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Endpoints;
using Microsoft.AspNetCore.Http;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>An ended grant, as the operator gets it back: the state names why it is no longer live.</summary>
internal sealed record SupportGrantRelinquished(Guid Id, string State);

/// <summary>
/// The operator gives back one of their own grants: a pending request is withdrawn, an approved grant ends.
/// The database derives the operator from the live session and locks the row, so a repeat or a race writes
/// nothing and another operator's grant and an unknown id give the same refusal.
/// </summary>
internal sealed class SupportGrantRelinquish(OperatorSessions sessions, OperatorSessionStore store)
{
    /// <summary>Ends or withdraws one own grant; already ended grants answer their state and write nothing.</summary>
    internal async Task<Result<SupportGrantRelinquished>> RelinquishAsync(
        HttpContext context, Guid grantId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<SupportGrantRelinquished>(SupportGrantRequests.Unauthenticated);
        }

        try
        {
            return await ExecuteAsync(hashes, grantId, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new AuditBusyException(exception);
        }
    }

    private async Task<Result<SupportGrantRelinquished>> ExecuteAsync(
        byte[][] hashes, Guid grantId, CancellationToken cancellationToken)
    {
        await using var command = store.DataSource.CreateCommand(
            "select outcome from evidgate.support_grant_relinquish(@hashes, @grant_id, @request_id, @trace_id)");
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        command.Parameters.AddWithValue("grant_id", grantId);
        command.Parameters.Add(new NpgsqlParameter<string?>("request_id", SupportRequestIds.RequestId));
        command.Parameters.Add(new NpgsqlParameter<string?>("trace_id", SupportRequestIds.TraceId));

        var outcome = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string
            ?? throw new InvalidOperationException("support_grant_relinquish answered no row");

        return outcome switch
        {
            "revoked" or "already_revoked" => Result.Success(
                new SupportGrantRelinquished(grantId, "revoked")),
            "expired" => Result.Success(new SupportGrantRelinquished(grantId, "expired")),
            "unauthenticated" => Result.Failure<SupportGrantRelinquished>(SupportGrantRequests.Unauthenticated),
            "not_found" => Result.Failure<SupportGrantRelinquished>(Error.NotFound("no such support grant")),
            var other => throw new InvalidOperationException($"support_grant_relinquish answered '{other}'"),
        };
    }
}
