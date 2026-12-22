using Evidgate.BuildingBlocks.Persistence.Tasks;

namespace Evidgate.Modules.Usage.Application.GateMetrics;

/// <summary>Payload of a <c>gate_metrics_snapshot</c> fire.</summary>
/// <param name="OrgBatch">Org ids read per page; the handler clamps it to <see cref="GateMetricSweeps.OrgBatch"/>.</param>
internal sealed record GateMetricSnapshotPayload(int OrgBatch);

/// <summary>
/// The gate metric snapshot job's schedule: a platform task on the maintenance queue, daily just after UTC
/// midnight so the previous ISO week is closed. The unique <c>(schedule_name, fire_at)</c> key is the election.
/// </summary>
internal static class GateMetricSweeps
{
    /// <summary>Task type and schedule name.</summary>
    public const string TaskType = "gate_metrics_snapshot";

    /// <summary>Daily at 00:05 UTC, just after the UTC midnight week boundary.</summary>
    public const string Cron = "5 0 * * *";

    /// <summary>The maintenance queue: the snapshot spans tenants and is platform work.</summary>
    public const string Queue = EvidgateSweeps.MaintenanceQueue;

    /// <summary>Org ids listed per page through the sweep role's definer.</summary>
    public const int OrgBatch = 100;

    /// <summary>Weeks of activity the G1 window looks back from the current ISO week's Monday.</summary>
    public const int LookbackWeeks = 52;

    /// <summary>The daily schedule: one row per fire, payload naming the page size.</summary>
    public static ScheduleDefinition Snapshot { get; } = new(
        name: TaskType,
        cron: Cron,
        queue: Queue,
        taskType: TaskType,
        payloadFactory: _ => $$"""{"org_batch":{{OrgBatch}}}""");
}
