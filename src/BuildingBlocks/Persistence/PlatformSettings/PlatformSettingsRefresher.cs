using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.BuildingBlocks.Persistence.PlatformSettings;

/// <summary>How a process keeps its applied settings current.</summary>
public sealed class PlatformSettingsRefreshOptions
{
    /// <summary>The longest a process goes without re-reading the pointers, with or without a notice.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Whether to wake on the database's notice; without it the poll alone applies changes.</summary>
    public bool Listen { get; set; } = true;
}

/// <summary>
/// Keeps every registered group's applied snapshot current. A notice only wakes the loop: what is applied always
/// comes from the pointer, so a lost, late or repeated notice changes nothing but the delay.
/// </summary>
internal sealed partial class PlatformSettingsRefresher(
    PlatformSettingsReader reader,
    NpgsqlDataSource dataSource,
    IOptions<PlatformSettingsRefreshOptions> options,
    ILogger<PlatformSettingsRefresher> logger) : BackgroundService
{
    private const string Channel = "evidgate_platform_setting";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (reader.GroupNames.Count == 0)
        {
            return;
        }

        // Host start does not wait for the database.
        await Task.Yield();
        try
        {
            await reader.ReportConfigurationDriftAsync(stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await FollowAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    LogInterrupted(logger, exception);
                    PlatformSettingsMetrics.RecordRefreshFailed();

                    // Notices sent while disconnected are lost, so read the pointers before waiting to reconnect.
                    await reader.RefreshAllAsync(stoppingToken).ConfigureAwait(false);
                    await Task.Delay(options.Value.PollInterval, stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }
    }

    private async Task FollowAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.PollInterval;
        if (!options.Value.Listen)
        {
            await Task.Delay(interval, stoppingToken).ConfigureAwait(false);
            await reader.RefreshAllAsync(stoppingToken).ConfigureAwait(false);
            await reader.ReportConfigurationDriftAsync(stoppingToken).ConfigureAwait(false);
            return;
        }

        await using var connection = await dataSource.OpenConnectionAsync(stoppingToken).ConfigureAwait(false);
        await using (var listen = new NpgsqlCommand($"listen {Channel}", connection))
        {
            await listen.ExecuteNonQueryAsync(stoppingToken).ConfigureAwait(false);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            // Reconcile after subscribing too, so a publish made while nothing listened is picked up.
            await reader.RefreshAllAsync(stoppingToken).ConfigureAwait(false);
            await reader.ReportConfigurationDriftAsync(stoppingToken).ConfigureAwait(false);
            await connection.WaitAsync(interval, stoppingToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 2783, Level = LogLevel.Warning,
        Message = "platform settings refresh was interrupted and will reconnect")]
    private static partial void LogInterrupted(ILogger logger, Exception exception);
}
