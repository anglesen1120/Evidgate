using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Healing.Application;

/// <summary>Payload of the <c>healing.ai_credit_reserve_reaper</c> task: the fire carries no input, the clock decides which holds are stale.</summary>
internal sealed record AiCreditReserveReaperPayload;

/// <summary>
/// Names of the AI credit reserve reaper: the periodic refund of holds whose call never settled, and the recording of
/// sends that were never recorded.
/// </summary>
internal static class AiCreditReserveReaperSweeps
{
    /// <summary>The task type the handler serves.</summary>
    public const string TaskType = "healing.ai_credit_reserve_reaper";

    /// <summary>The schedule's own name; the fire key is <c>(schedule_name, fire_at)</c>, so one fire runs once.</summary>
    public const string ScheduleName = "ai-credit-reserve-reaper";

    /// <summary>Every five minutes: a hold that outlived its call's whole time budget is refunded without waiting for a day.</summary>
    public const string Cron = "*/5 * * * *";

    /// <summary>The most stale holds, and the most unrecorded sends, one fire takes; the rest wait for the next tick.</summary>
    public const int MaxPerFire = 500;

    /// <summary>A hold is stale only after its call's whole budget plus this slack has passed.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(5);

    public static ScheduleDefinition Reaper { get; } = new(
        name: ScheduleName,
        cron: Cron,
        queue: EvidgateSweeps.MaintenanceQueue,
        taskType: TaskType,
        payloadFactory: _ => "{}");
}

/// <summary>
/// Platform task: reads every tenant's unrecorded sends and stale credit holds through the sweep role's definer
/// functions, then records or refunds each one inside its own short tenant transaction. The scans span tenants and run
/// outside any tenant scope; each write is made only under the row's own tenant. A failed row is logged without tenant
/// content and skipped so the rest land.
/// </summary>
/// <remarks>
/// The handler is a singleton like every task handler, so the scoped meter and transaction helper are resolved from a
/// DI scope per row. A hold whose call is still running is untouched: one hold covers every attempt of a call, so the
/// cut-off is <see cref="HealingLlmOptions.TotalTimeout"/> per attempt plus <see cref="AiCreditReserveReaperSweeps.Grace"/>.
/// </remarks>
internal sealed partial class AiCreditReserveReaperTaskHandler(
    IWorkerSchedDataSource sweep,
    IServiceScopeFactory serviceScopes,
    IOptions<HealingLlmOptions> options,
    TimeProvider clock,
    ILogger<AiCreditReserveReaperTaskHandler> logger) : ITaskHandler<AiCreditReserveReaperPayload>
{
    private const string StaleReservesSql =
        "select org_id, project_id, call_id, amount_micro from evidgate.stale_ai_credit_reserves(@before, @limit)";

    private const string StaleTransfersSql =
        "select org_id, project_id, id from evidgate.stale_ai_transfer_intents(@before, @limit)";

    /// <inheritdoc />
    public string TaskType => AiCreditReserveReaperSweeps.TaskType;

    /// <inheritdoc />
    public bool RequiresTenant => false;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        AiCreditReserveReaperPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var cutoff = clock.GetUtcNow()
            - (options.Value.TotalTimeout * HealingLlmRequestRules.MaxAttempts) - AiCreditReserveReaperSweeps.Grace;
        await RecordTransfersAsync(cutoff, cancellationToken).ConfigureAwait(false);
        var stale = await ReadStaleAsync(cutoff, cancellationToken).ConfigureAwait(false);

        var refunded = 0;
        var alreadySettled = 0;
        var failed = 0;

        foreach (var reserve in stale)
        {
            try
            {
                await using var services = serviceScopes.CreateAsyncScope();
                var transactions = services.ServiceProvider.GetRequiredService<HealingLlmTransactions>();
                var meter = services.ServiceProvider.GetRequiredService<IAiCreditMeter>();

                // A zero consumed amount is a full refund; false means another settlement already holds the reserve.
                var settled = await transactions.RunAsync(
                    reserve.OrgId,
                    reserve.ProjectId,
                    // The call may have reached the provider, so the platform keeps the whole hold on its day.
                    ct => meter.SettleAsync(reserve.OrgId, reserve.CallId, reserve.AmountMicro, 0, reserve.AmountMicro, ct).AsTask(),
                    cancellationToken).ConfigureAwait(false);

                if (settled)
                {
                    refunded++;
                }
                else
                {
                    alreadySettled++;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                failed++;
                LogRowFailed(exception.GetType().Name);
            }
        }

        LogSwept(stale.Count, refunded, alreadySettled, failed);
    }

    private async Task RecordTransfersAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        var stale = await ReadStaleTransfersAsync(before, cancellationToken).ConfigureAwait(false);
        var recorded = 0;
        var failed = 0;

        foreach (var (orgId, projectId, intentId) in stale)
        {
            try
            {
                await using var services = serviceScopes.CreateAsyncScope();
                var transactions = services.ServiceProvider.GetRequiredService<HealingLlmTransactions>();
                var resolver = services.ServiceProvider.GetRequiredService<AiTransferIntentResolver>();

                if (await transactions
                        .RunAsync(orgId, projectId, ct => resolver.ResolveAsync(intentId, ct), cancellationToken)
                        .ConfigureAwait(false))
                {
                    recorded++;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                failed++;
                LogTransferFailed(exception.GetType().Name);
            }
        }

        LogTransfersSwept(stale.Count, recorded, failed);
    }

    private async Task<List<(Guid OrgId, Guid ProjectId, Guid IntentId)>> ReadStaleTransfersAsync(
        DateTimeOffset before,
        CancellationToken cancellationToken)
    {
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(StaleTransfersSql, connection);
        command.Parameters.AddWithValue("before", before);
        command.Parameters.AddWithValue("limit", AiCreditReserveReaperSweeps.MaxPerFire);

        var rows = new List<(Guid, Guid, Guid)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2)));
        }

        return rows;
    }

    private async Task<List<StaleReserve>> ReadStaleAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(StaleReservesSql, connection);
        command.Parameters.AddWithValue("before", before);
        command.Parameters.AddWithValue("limit", AiCreditReserveReaperSweeps.MaxPerFire);

        var rows = new List<StaleReserve>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new StaleReserve(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetGuid(2),
                reader.GetInt64(3)));
        }

        return rows;
    }

    [LoggerMessage(
        EventId = 8620,
        Level = LogLevel.Information,
        Message = "AI credit reserve reaper swept {Swept} stale holds: refunded {Refunded}, already settled {AlreadySettled}, failed {Failed}")]
    private partial void LogSwept(int swept, int refunded, int alreadySettled, int failed);

    [LoggerMessage(
        EventId = 8621,
        Level = LogLevel.Warning,
        Message = "AI credit reserve settlement failed ({ExceptionType}); the reaper continues with the next hold")]
    private partial void LogRowFailed(string exceptionType);

    [LoggerMessage(
        EventId = 8631,
        Level = LogLevel.Information,
        Message = "AI transfer sweep took {Swept} unrecorded sends: recorded {Recorded}, failed {Failed}")]
    private partial void LogTransfersSwept(int swept, int recorded, int failed);

    [LoggerMessage(
        EventId = 8632,
        Level = LogLevel.Warning,
        Message = "Recording an unrecorded AI send failed ({ExceptionType}); the sweep continues with the next one")]
    private partial void LogTransferFailed(string exceptionType);

    private sealed record StaleReserve(Guid OrgId, Guid ProjectId, Guid CallId, long AmountMicro);
}
