using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;

namespace Evidgate.Modules.Evidence.Application.StorageUsage;

/// <summary>The roll-up's switch. Defaults to running: the job only reads and appends metering rows.</summary>
internal sealed class StorageUsageOptions
{
    /// <summary>Configuration section (<c>EVIDGATE__STORAGEUSAGE__ENABLED</c>).</summary>
    public const string SectionName = "EVIDGATE:StorageUsage";

    /// <summary>False stops the scan before it enqueues any tenant task.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>The fixed task types, schedule and queue of the daily storage roll-up.</summary>
internal static class StorageUsageSweeps
{
    public const string ScanTaskType = "evidence.storage_usage_scan";
    public const string OrgTaskType = "evidence.storage_usage_org";
    public const string ProjectTaskType = "evidence.storage_usage";

    public static ScheduleDefinition Schedule { get; } = new(
        name: "evidence-storage-usage-scan",
        cron: "0 2 * * *",
        queue: EvidgateSweeps.MaintenanceQueue,
        taskType: ScanTaskType,
        payloadFactory: fireAt => JsonSerializer.Serialize(
            new { cycle = fireAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }));
}
