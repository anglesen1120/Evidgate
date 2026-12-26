using System.Data.Common;
using Dapper;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Evidgate.Modules.Identity.SignUpSwitch;

/// <summary>Sign-up as the operator sees it.</summary>
/// <param name="Open">Whether sign-up is open; false while nobody has set the switch.</param>
/// <param name="MaxTotal">How many self-made workspaces may exist in all; 0 while nobody has set the switch.</param>
/// <param name="MaxPerDay">How many may be made in one day; 0 while nobody has set the switch.</param>
/// <param name="Reason">Why it was last set.</param>
/// <param name="SetBy">The operator who last set it.</param>
/// <param name="At">When it was last set.</param>
/// <param name="Version">The row version the next change has to name; 0 while nobody has set it.</param>
internal sealed record SignUpSwitchState(
    bool Open, int MaxTotal, int MaxPerDay, string? Reason, Guid? SetBy, DateTimeOffset? At, int Version);

/// <summary>
/// The operator's read and write of the sign-up switch and its two ceilings, on a connection of the operator-auth
/// role. The database derives the operator from the live session, checks the sign-in age and the version, and writes
/// the switch and its audit row in one transaction; no API or worker role can write the row.
/// </summary>
internal sealed partial class SignUpSwitchAdministration(ILogger<SignUpSwitchAdministration> logger)
{
    private const string Columns =
        "outcome, is_open as IsOpen, max_total as MaxTotal, max_per_day as MaxPerDay, reason, set_by as SetBy, at, version";

    private const string Read =
        "select " + Columns + " from evidgate.sign_up_switch_read_operator(@hashes::bytea[])";

    private const string Write =
        "select " + Columns + " from evidgate.sign_up_switch_set_operator("
        + "@hashes::bytea[], @open::boolean, @maxTotal::integer, @maxPerDay::integer, @reason::text, "
        + "@expected::integer, @requestId::text)";

    public static ValueTask<Result<SignUpSwitchState>> ReadAsync(
        DbDataSource operatorAuth, byte[][] sessionHashes, CancellationToken cancellationToken) =>
        RunAsync(operatorAuth, Read, new { hashes = sessionHashes }, cancellationToken);

    /// <summary>Opens or shuts sign-up with these ceilings if the switch still has <paramref name="expectedVersion"/>.</summary>
    public async ValueTask<Result<SignUpSwitchState>> SetAsync(
        DbDataSource operatorAuth,
        byte[][] sessionHashes,
        bool open,
        int maxTotal,
        int maxPerDay,
        string reason,
        int expectedVersion,
        string? requestId,
        CancellationToken cancellationToken)
    {
        var written = await RunAsync(
                operatorAuth,
                Write,
                new
                {
                    hashes = sessionHashes,
                    open,
                    maxTotal,
                    maxPerDay,
                    reason,
                    expected = expectedVersion,
                    requestId,
                },
                cancellationToken)
            .ConfigureAwait(false);
        if (written.IsSuccess)
        {
            // Who opened or shut it; the reason text stays in the audit trail, not in the log.
            var state = written.Value;
            LogSet(state.Open, state.MaxTotal, state.MaxPerDay, state.SetBy, state.Version);
        }

        return written;
    }

    private static async ValueTask<Result<SignUpSwitchState>> RunAsync(
        DbDataSource operatorAuth, string statement, object parameters, CancellationToken cancellationToken)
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
            // A sign-up in flight held the switch too long: nothing was written and the command can be sent again.
            throw new AuditBusyException(exception);
        }

        return row.Outcome switch
        {
            "ok" or "set" => Result.Success(new SignUpSwitchState(
                row.IsOpen!.Value, row.MaxTotal!.Value, row.MaxPerDay!.Value, row.Reason, row.SetBy, row.At,
                row.Version!.Value)),
            "stale" => Result.Failure<SignUpSwitchState>(
                Error.PreconditionFailed("the switch changed since you read it; read it again")),
            "sign_in_required" => Result.Failure<SignUpSwitchState>(Error.Denied(
                "sign_in_required",
                "changing the sign-up switch needs a sign-in from the last fifteen minutes; sign in again")),
            "unauthenticated" => Result.Failure<SignUpSwitchState>(new Error(
                ApiErrorCode.Unauthenticated, "sign in to the operator console", StatusCodes.Status401Unauthorized)),
            var other => throw new InvalidOperationException($"the sign-up switch answered '{other}'"),
        };
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Sign-up switch set: open={Open} max_total={MaxTotal} max_per_day={MaxPerDay} set_by={SetBy} version={Version}")]
    private partial void LogSet(bool open, int maxTotal, int maxPerDay, Guid? setBy, int version);

    private sealed class SwitchRow
    {
        public string Outcome { get; init; } = string.Empty;
        public bool? IsOpen { get; init; }
        public int? MaxTotal { get; init; }
        public int? MaxPerDay { get; init; }
        public string? Reason { get; init; }
        public Guid? SetBy { get; init; }
        public DateTimeOffset? At { get; init; }
        public int? Version { get; init; }
    }
}

/// <summary>Registration of the sign-up switch's operator administration.</summary>
internal static class SignUpSwitchRegistration
{
    internal static IServiceCollection AddSignUpSwitchAdministration(this IServiceCollection services)
    {
        services.TryAddSingleton<SignUpSwitchAdministration>();
        return services;
    }
}
