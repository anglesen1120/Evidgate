using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Evidgate.BuildingBlocks.Persistence.PlatformSettings;

/// <summary>Payload of the unused-secret sweep.</summary>
/// <param name="BatchSize">Most versions one run erases.</param>
public sealed record PlatformSecretRetirePayload(int BatchSize);

/// <summary>
/// Erases secret versions nothing will use again: staged ones no publish took and superseded ones past their
/// grace. The database chooses them; a version the current revision names is never touched.
/// </summary>
public sealed partial class PlatformSecretRetireTaskHandler(
    IWorkerSchedDataSource dataSource,
    ILogger<PlatformSecretRetireTaskHandler> logger) : ITaskHandler<PlatformSecretRetirePayload>
{
    /// <summary>Handler key and schedule name.</summary>
    public const string Type = "platform_secret.retire";

    /// <summary>Hourly: ciphertext nothing uses should not wait a day to be erased.</summary>
    public static ScheduleDefinition Schedule { get; } = new(
        name: Type,
        cron: "20 * * * *",
        queue: EvidgateSweeps.MaintenanceQueue,
        taskType: Type,
        payloadFactory: _ => TaskPayloadSerializer.Serialize(new PlatformSecretRetirePayload(100)));

    /// <inheritdoc />
    public string TaskType => Type;

    /// <inheritdoc />
    public bool RequiresTenant => false;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        PlatformSecretRetirePayload payload, ITenantScope? scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        await using var connection = await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "select evidgate.platform_secret_retire_unused(@limit)", connection);
        command.Parameters.AddWithValue("limit", payload.BatchSize);

        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is int retired && retired > 0)
        {
            LogRetired(logger, retired);
        }
    }

    [LoggerMessage(EventId = 2784, Level = LogLevel.Information,
        Message = "platform_secret.retire erased {Retired} unused secret versions")]
    private static partial void LogRetired(ILogger logger, int retired);
}
