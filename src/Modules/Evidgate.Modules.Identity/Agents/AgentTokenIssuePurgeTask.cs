using Dapper;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Identity.Agents;

/// <summary>Payload of the <c>agent-token-issue-purge</c> task.</summary>
/// <param name="Limit">Rows deleted per batch (the function caps it at 10 000).</param>
internal sealed record AgentTokenIssuePurgePayload(int Limit);

/// <summary>Names of the sweep that drops spent assertion ids a day after their expiry.</summary>
internal static class AgentTokenIssueSweeps
{
    public const string TaskType = "agent-token-issue-purge";

    /// <summary>Hourly, off the hour.</summary>
    public const string Cron = "25 * * * *";

    public const int BatchSize = 10_000;

    /// <summary>Bounded so that a fire never outlives its lease; the rest waits for the next one.</summary>
    public const int MaxBatchesPerFire = 50;

    public static ScheduleDefinition Purge { get; } = new(
        name: TaskType,
        cron: Cron,
        queue: EvidgateSweeps.MaintenanceQueue,
        taskType: TaskType,
        payloadFactory: _ => """{"limit":10000}""");
}

/// <summary>
/// A platform task: the sweep role alone may execute the owner-owned definer function, and it takes no tenant scope.
/// </summary>
internal sealed partial class AgentTokenIssuePurgeTaskHandler(
    IWorkerSchedDataSource sweep,
    ILogger<AgentTokenIssuePurgeTaskHandler> logger) : ITaskHandler<AgentTokenIssuePurgePayload>
{
    private const string PurgeCall = "select evidgate.purge_expired_agent_token_issue(@limit)";

    public string TaskType => AgentTokenIssueSweeps.TaskType;

    public bool RequiresTenant => false;

    public async ValueTask HandleAsync(
        AgentTokenIssuePurgePayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        var limit = Math.Clamp(payload.Limit, 1, AgentTokenIssueSweeps.BatchSize);
        var removed = 0;

        for (var batch = 0; batch < AgentTokenIssueSweeps.MaxBatchesPerFire; batch++)
        {
            var deleted = await connection.ExecuteScalarAsync<int>(
                new CommandDefinition(PurgeCall, new { limit }, cancellationToken: cancellationToken)).ConfigureAwait(false);
            removed += deleted;

            if (deleted < limit)
            {
                break;
            }
        }

        LogPurged(removed, limit);
    }

    [LoggerMessage(
        EventId = 2496,
        Level = LogLevel.Information,
        Message = "Sweep evidgate.purge_expired_agent_token_issue removed {Removed} rows (batch limit {Limit})")]
    private partial void LogPurged(int removed, int limit);
}
