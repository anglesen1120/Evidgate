using Evidgate.BuildingBlocks.Persistence.Audit;
using System.Data.Common;
using Dapper;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Evidgate.Modules.Healing.Application;

/// <summary>Why a console write of the platform switch did not happen.</summary>
internal enum HealingSystemSwitchRefusal
{
    None,
    Invalid,
    Unauthenticated,
    Stale,
    SignInRequired,
}

/// <summary>The stored switch row, or the reason nothing was written.</summary>
internal sealed record HealingSystemSwitchResult(
    HealingSystemSwitchRefusal Refusal, HealingSwitchView? Switch = null, Error? Error = null);

/// <summary>
/// The console's write of the platform switch row, through
/// <c>evidgate.healing_switch_set_system_operator</c> on a connection of the operator-auth role: the definer resolves
/// the signed-in operator, refuses a stale version, calls the existing switch definer and records the operator audit
/// row in one transaction. No API or worker role can write the row.
/// This file is the only place in <c>src/</c> that names the switch definers (the architecture suite pins that).
/// </summary>
/// <param name="apply">The V1 clamp.</param>
/// <param name="logger">The structured event that records the change.</param>
internal sealed partial class HealingSystemSwitchWriter(
    IHealingApplyPolicy apply,
    ILogger<HealingSystemSwitchWriter> logger)
{
    private const string SetSystem = """
        select outcome, mode, reason, set_by as SetBy, at, version
          from evidgate.healing_switch_set_system_operator(
               @hashes::bytea[], @mode::text, @reason::text, @expected::integer, @requestId::text)
        """;

    /// <summary>
    /// Judges the pair with the shared V1 gate, then writes it if the row still has
    /// <paramref name="expectedVersion"/> (0 when there is no row).
    /// </summary>
    /// <param name="operatorAuth">A data source of the operator-auth role.</param>
    /// <param name="sessionHashes">The hashes of the session tokens the request presented.</param>
    /// <param name="mode">The requested mode token.</param>
    /// <param name="reason">The optional reason, 1–2000 Unicode code points.</param>
    /// <param name="expectedVersion">The version the caller read.</param>
    /// <param name="requestId">The request the audit row is correlated with.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async ValueTask<HealingSystemSwitchResult> SetAsync(
        DbDataSource operatorAuth,
        byte[][] sessionHashes,
        string? mode,
        string? reason,
        int expectedVersion,
        string? requestId,
        CancellationToken cancellationToken)
    {
        if (HealingModeGate.Check(mode, reason, apply.IsApplyEnabled) is { } invalid)
        {
            return new HealingSystemSwitchResult(HealingSystemSwitchRefusal.Invalid, Error: invalid);
        }

        await using var connection = await operatorAuth.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        SystemSwitchRow row;
        try
        {
            row = await connection.QuerySingleAsync<SystemSwitchRow>(
                new CommandDefinition(
                    SetSystem,
                    new { hashes = sessionHashes, mode, reason, expected = expectedVersion, requestId },
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            // Someone else holds the row: nothing was written and the stop is safe to send again.
            throw new AuditBusyException(exception);
        }

        if (row.Outcome != "set")
        {
            return row.Outcome switch
            {
                "stale" => new HealingSystemSwitchResult(HealingSystemSwitchRefusal.Stale),
                "sign_in_required" => new HealingSystemSwitchResult(
                    HealingSystemSwitchRefusal.SignInRequired,
                    Error: Error.Denied(
                        "sign_in_required",
                        "changing the platform switch needs a sign-in from the last fifteen minutes; sign in again")),
                _ => new HealingSystemSwitchResult(HealingSystemSwitchRefusal.Unauthenticated),
            };
        }

        // Who set the platform row and to what; the reason text stays out of the log (00 §5.7 S3).
        LogSystemSwitchSet(row.Mode!, row.SetBy!.Value, row.Version!.Value);
        return new HealingSystemSwitchResult(
            HealingSystemSwitchRefusal.None,
            new HealingSwitchView(
                HealingSwitchScopes.System,
                ProjectId: null,
                row.Mode!,
                row.Reason,
                row.SetBy.Value,
                row.At!.Value,
                row.Version.Value));
    }

    [LoggerMessage(
        EventId = 8603,
        Level = LogLevel.Information,
        Message = "Platform healing switch set: mode={Mode} set_by={SetBy} version={Version}")]
    private partial void LogSystemSwitchSet(string mode, Guid setBy, int version);

    /// <summary>One row of the definer's <c>RETURNS TABLE</c>; everything but the outcome is null on a refusal.</summary>
    internal sealed class SystemSwitchRow
    {
        public string Outcome { get; init; } = string.Empty;
        public string? Mode { get; init; }
        public string? Reason { get; init; }
        public Guid? SetBy { get; init; }
        public DateTimeOffset? At { get; init; }
        public int? Version { get; init; }
    }
}

/// <summary>Reads the platform switch row, which the application role may see without a tenant.</summary>
internal sealed class HealingSystemSwitchReader(NpgsqlDataSource dataSource)
{
    private const string ReadSystem = """
        select mode, reason, set_by as SetBy, at, version
          from public.healing_switch
         where scope = 'system'
        """;

    /// <summary>The platform row, or null when the switch was never set.</summary>
    internal async Task<HealingSwitchView?> ReadAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<HealingSystemSwitchWriter.SystemSwitchRow>(
            new CommandDefinition(ReadSystem, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null
            ? null
            : new HealingSwitchView(
                HealingSwitchScopes.System,
                ProjectId: null,
                row.Mode!,
                row.Reason,
                row.SetBy!.Value,
                row.At!.Value,
                row.Version!.Value);
    }

    /// <summary>True when the platform switch is off, or cannot be read.</summary>
    internal async Task<bool> IsDisabledAsync(CancellationToken cancellationToken)
    {
        try
        {
            var current = await ReadAsync(cancellationToken).ConfigureAwait(false);
            return current?.Mode == HealingAvailabilityModes.Disabled;
        }
        catch (NpgsqlException)
        {
            return true;
        }
    }
}
