using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;

namespace Evidgate.Modules.Evidence.Application.Deletion;

/// <summary>The retention job's switches. Both default to the safe value: it runs, and it changes nothing.</summary>
internal sealed class RetentionJobOptions
{
    /// <summary>Configuration section (<c>EVIDGATE__RETENTION__ENABLED</c>, <c>…__DRYRUN</c>).</summary>
    public const string SectionName = "EVIDGATE:Retention";

    /// <summary>False stops the job before any storage call.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>True logs what the job would do and writes nothing.</summary>
    public bool DryRun { get; set; } = true;
}

/// <summary>The orphan sweeper's switches, with the same defaults as <see cref="RetentionJobOptions"/>.</summary>
internal sealed class OrphanSweepOptions
{
    /// <summary>Configuration section (<c>EVIDGATE__SWEEP__ENABLED</c>, <c>…__DRYRUN</c>).</summary>
    public const string SectionName = "EVIDGATE:Sweep";

    /// <summary>False stops the sweeper before any storage call.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>True logs what the sweeper would do and writes nothing.</summary>
    public bool DryRun { get; set; } = true;
}

/// <summary>The fixed bounds, task types and schedules of both jobs.</summary>
internal static class ArtifactSweeps
{
    public const string RetentionScanTaskType = "evidence.retention_scan";
    public const string RetentionTaskType = "evidence.retention";
    public const string OrphanScanTaskType = "evidence.orphan_sweep_scan";
    public const string OrphanTaskType = "evidence.orphan_sweep";

    public const string ObjectDeletedAction = "artifact.object_deleted";
    public const string RejectedBySweepAction = "artifact.sweep_rejected";
    public const string SweptOrphanAction = "artifact.swept_orphan";

    /// <summary>Rows per statement batch.</summary>
    public const int RowBatch = 500;

    /// <summary>Where a dry-run count stops.</summary>
    public const int CountCap = 10_000;

    /// <summary>Newest, and also oldest, ready objects the sweeper asks for before it changes anything.</summary>
    public const int CanaryRows = 5;

    /// <summary>More rows than this found missing by one task reads as a wrong store: it rejects none of them.</summary>
    public const int MissingRejectionCeiling = 100;

    /// <summary>Orphan deletions recorded per audit transaction.</summary>
    public const int OrphanAuditBatch = 100;

    /// <summary>Keys per listing page.</summary>
    public const int ListPageSize = 1000;

    /// <summary>Listing pages one task reads before it hands the cursor to the next one.</summary>
    public const int MaxPagesPerTask = 10;

    /// <summary>Tenants per scan page.</summary>
    public const int OrgBatch = 200;

    /// <summary>Failed deletions in a row that stop a task: the store is down, and the queue retries later.</summary>
    public const int ConsecutiveFailureLimit = 10;

    /// <summary>Kept well under the task lease, so a continuation starts before the lease could be taken over.</summary>
    public static readonly TimeSpan TimeBudget = TimeSpan.FromSeconds(200);

    /// <summary>A presigned PUT lives minutes and the <c>pending/</c> lifecycle a day; after that no upload can finish.</summary>
    public static readonly TimeSpan StaleUploadAfter = TimeSpan.FromHours(24);

    /// <summary>A younger pending deletion belongs to the retention job.</summary>
    public static readonly TimeSpan StuckDeletionAfter = TimeSpan.FromHours(1);

    /// <summary>An object no row accounts for is left this long, by the store's own clock.</summary>
    public static readonly TimeSpan OrphanGrace = TimeSpan.FromHours(48);

    /// <summary>The second "absent" answer must be at least this long after the first: a different hourly sweep.</summary>
    public static readonly TimeSpan AbsenceConfirmAfter = TimeSpan.FromMinutes(45);

    /// <summary>A reprocess request with no report after this long is abandoned and no longer holds its artifact.</summary>
    public static readonly TimeSpan ReprocessHoldsFor = TimeSpan.FromDays(7);

    /// <summary>The time an audit write gets after the pass that owes it was cancelled.</summary>
    public static readonly TimeSpan AuditGrace = TimeSpan.FromSeconds(10);

    public static readonly AuditActor SystemActor = new(AuditActorTypes.System, "system");

    public static ScheduleDefinition RetentionSchedule { get; } = new(
        name: "evidence-retention-scan",
        cron: "0 3 * * *",
        queue: EvidgateSweeps.MaintenanceQueue,
        taskType: RetentionScanTaskType,
        payloadFactory: fireAt => Cycle(fireAt, "yyyy-MM-dd"));

    public static ScheduleDefinition OrphanSchedule { get; } = new(
        name: "evidence-orphan-sweep",
        cron: "17 * * * *",
        queue: EvidgateSweeps.MaintenanceQueue,
        taskType: OrphanScanTaskType,
        payloadFactory: fireAt => Cycle(fireAt, "yyyy-MM-ddTHH"));

    private static string Cycle(DateTimeOffset fireAt, string format) =>
        System.Text.Json.JsonSerializer.Serialize(
            new { cycle = fireAt.UtcDateTime.ToString(format, System.Globalization.CultureInfo.InvariantCulture) });
}
