using System.Globalization;
using Dapper;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Notifications.Delivery;

/// <summary>Names of the notification retention sweep: sealed invite tokens, blanked addresses and old rows.</summary>
internal static class NotificationRetentionSweeps
{
    internal const string TaskTypeName = "notification.retention";

    internal const string Cron = "0 * * * *";

    internal const int BatchSize = 1000;

    internal const int MaxBatchesPerFire = 20;

    internal static ScheduleDefinition Schedule { get; } = new(
        name: TaskTypeName,
        cron: Cron,
        queue: EvidgateSweeps.MaintenanceQueue,
        taskType: TaskTypeName,
        payloadFactory: _ => string.Create(CultureInfo.InvariantCulture, $"{{\"limit\":{BatchSize}}}"));
}

/// <summary>Payload of a <c>notification.retention</c> fire.</summary>
internal sealed record NotificationRetentionPayload(int Limit);

/// <summary>
/// Platform task: calls the owner <c>evidgate.notification_retention</c> function as <c>evidgate_worker_sched</c> in
/// bounded batches until the backlog is drained or the fire's batch budget is spent. The function writes its own
/// audit row per call; the handler only logs how many rows it touched.
/// </summary>
internal sealed partial class NotificationRetentionTaskHandler(
    IWorkerSchedDataSource sweep,
    ILogger<NotificationRetentionTaskHandler> logger) : ITaskHandler<NotificationRetentionPayload>
{
    private const string RetentionFunctionCall = "select evidgate.notification_retention(@limit)";

    /// <inheritdoc />
    public string TaskType => NotificationRetentionSweeps.TaskTypeName;

    /// <inheritdoc />
    public bool RequiresTenant => false;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        NotificationRetentionPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var limit = Math.Clamp(payload.Limit, 1, 10_000);
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);

        var touched = 0;
        for (var batch = 0; batch < NotificationRetentionSweeps.MaxBatchesPerFire; batch++)
        {
            var count = await connection.ExecuteScalarAsync<int>(
                new CommandDefinition(RetentionFunctionCall, new { limit }, cancellationToken: cancellationToken))
                .ConfigureAwait(false);
            touched += count;

            if (count < limit)
            {
                break;
            }
        }

        NotificationLog.Retention(logger, touched, limit);
    }
}
