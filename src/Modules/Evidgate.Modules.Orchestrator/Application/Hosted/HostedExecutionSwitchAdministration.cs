using System.Data.Common;
using Dapper;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Evidgate.Modules.Orchestrator.Application.Hosted;

/// <summary>The platform switch as the operator sees it.</summary>
/// <param name="Open">Whether hosted execution is open; false while nobody has set the switch.</param>
/// <param name="Reason">Why it was last set.</param>
/// <param name="SetBy">The operator who last set it.</param>
/// <param name="At">When it was last set.</param>
/// <param name="Version">The row version the next change has to name; 0 while nobody has set it.</param>
internal sealed record HostedExecutionSwitch(
    bool Open, string? Reason, Guid? SetBy, DateTimeOffset? At, int Version);

/// <summary>
/// The operator's read and write of the platform switch, on a connection of the operator-auth role. The database
/// derives the operator from the live session, checks the sign-in age and the version, and writes the switch and its
/// audit row in one transaction; no API or worker role can write the row.
/// </summary>
internal sealed partial class HostedExecutionSwitchAdministration(ILogger<HostedExecutionSwitchAdministration> logger)
{
    private const string Columns = "outcome, is_open as IsOpen, reason, set_by as SetBy, at, version";

    private const string Read =
        "select " + Columns + " from evidgate.hosted_execution_switch_read_operator(@hashes::bytea[])";

    private const string Write =
        "select " + Columns + " from evidgate.hosted_execution_switch_set_operator("
        + "@hashes::bytea[], @open::boolean, @reason::text, @expected::integer, @requestId::text)";

    public static async ValueTask<Result<HostedExecutionSwitch>> ReadAsync(
        DbDataSource operatorAuth,
        byte[][] sessionHashes,
        CancellationToken cancellationToken) =>
        await RunAsync(operatorAuth, Read, new { hashes = sessionHashes }, cancellationToken).ConfigureAwait(false);

    /// <summary>Stops or opens hosted execution if the switch still has <paramref name="expectedVersion"/>.</summary>
    public async ValueTask<Result<HostedExecutionSwitch>> SetAsync(
        DbDataSource operatorAuth,
        byte[][] sessionHashes,
        bool open,
        string reason,
        int expectedVersion,
        string? requestId,
        CancellationToken cancellationToken)
    {
        var written = await RunAsync(
                operatorAuth,
                Write,
                new { hashes = sessionHashes, open, reason, expected = expectedVersion, requestId },
                cancellationToken)
            .ConfigureAwait(false);
        if (written.IsSuccess)
        {
            // Who stopped or opened it; the reason text stays in the audit trail, not in the log.
            LogSet(written.Value.Open, written.Value.SetBy, written.Value.Version);
        }

        return written;
    }

    private static async ValueTask<Result<HostedExecutionSwitch>> RunAsync(
        DbDataSource operatorAuth,
        string statement,
        object parameters,
        CancellationToken cancellationToken)
    {
        await using var connection = await operatorAuth.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        SwitchRow row;
        try
        {
            row = await connection.QuerySingleAsync<SwitchRow>(
                new CommandDefinition(statement, parameters, cancellationToken: cancellationToken))
                .ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            // Claims in flight held the switch too long: nothing was written and the command can be sent again.
            throw new AuditBusyException(exception);
        }

        return row.Outcome switch
        {
            "ok" or "set" => Result.Success(
                new HostedExecutionSwitch(row.IsOpen!.Value, row.Reason, row.SetBy, row.At, row.Version!.Value)),
            "stale" => Result.Failure<HostedExecutionSwitch>(
                Error.PreconditionFailed("the switch changed since you read it; read it again")),
            "sign_in_required" => Result.Failure<HostedExecutionSwitch>(Error.Denied(
                "sign_in_required",
                "changing the hosted execution switch needs a sign-in from the last fifteen minutes; sign in again")),
            "unauthenticated" => Result.Failure<HostedExecutionSwitch>(new Error(
                ApiErrorCode.Unauthenticated, "sign in to the operator console", StatusCodes.Status401Unauthorized)),
            var other => throw new InvalidOperationException($"the hosted execution switch answered '{other}'"),
        };
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Hosted execution switch set: open={Open} set_by={SetBy} version={Version}")]
    private partial void LogSet(bool open, Guid? setBy, int version);

    private sealed class SwitchRow
    {
        public string Outcome { get; init; } = string.Empty;
        public bool? IsOpen { get; init; }
        public string? Reason { get; init; }
        public Guid? SetBy { get; init; }
        public DateTimeOffset? At { get; init; }
        public int? Version { get; init; }
    }
}
