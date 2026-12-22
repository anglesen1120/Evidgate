using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Healing.Application;

/// <summary>Payload of the <c>healing.ai_credit_reserve_reaper</c> task: the fire carries no input, the clock decides which holds are stale.</summary>
internal sealed record AiCreditReserveReaperPayload;

/// <summary>Names of the AI credit reserve reaper: the periodic refund of holds whose call never settled.</summary>
internal static class AiCreditReserveReaperSweeps
{
    /// <summary>The task type the handler serves.</summary>
    public const string TaskType = "healing.ai_credit_reserve_reaper";

    /// <summary>The schedule's own name; the fire key is <c>(schedule_name, fire_at)</c>, so one fire runs once.</summary>
    public const string ScheduleName = "ai-credit-reserve-reaper";

    /// <summary>Every five minutes: a hold that outlived its call's whole time budget is refunded without waiting for a day.</summary>
    public const string Cron = "*/5 * * * *";

    /// <summary>The most stale holds one fire refunds; older ones wait for the next tick.</summary>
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
/// Platform task: reads every tenant's stale credit holds through the sweep role's definer function, then refunds each
/// one inside its own short tenant transaction. The scan spans tenants and runs outside any tenant scope; the refund
/// writes only under the hold's own tenant. A failed row is logged without tenant content and skipped so the rest land.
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
                    ct => meter.SettleAsync(reserve.OrgId, reserve.CallId, reserve.AmountMicro, 0, ct).AsTask(),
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

    private sealed record StaleReserve(Guid OrgId, Guid ProjectId, Guid CallId, long AmountMicro);
}
