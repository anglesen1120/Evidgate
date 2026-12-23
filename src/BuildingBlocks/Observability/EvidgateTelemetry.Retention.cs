using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>What the artifact retention job and the orphan sweeper did. No tenant, id or key in any label.</summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Counter of artifacts whose object is verified gone and whose row is <c>deleted</c>.</summary>
    public const string RetentionObjectsDeletedMetricName = "evidgate_retention_objects_deleted_total";

    /// <summary>Counter of storage steps a pass could not finish and will retry.</summary>
    public const string RetentionFailuresMetricName = "evidgate_retention_failures_total";

    /// <summary>Counter of inconsistencies the sweeper repaired.</summary>
    public const string SweepRepairsMetricName = "evidgate_sweep_orphans_repaired_total";

    /// <summary>Histogram of the rows a finished retention run left in <c>pending_delete</c>.</summary>
    public const string RetentionBacklogMetricName = "evidgate_retention_pending_delete_backlog";

    /// <summary>Histogram of the orphan objects a sweep found and could not remove.</summary>
    public const string SweepOpenOrphansMetricName = "evidgate_sweep_orphans_open";

    private static readonly Counter<long> RetentionObjectsDeleted = EvidgateMeter.Instance.CreateCounter<long>(
        RetentionObjectsDeletedMetricName,
        unit: "{artifact}",
        description: "Artifacts whose object is verified gone and whose row moved to deleted. No labels.");

    private static readonly Counter<long> RetentionFailures = EvidgateMeter.Instance.CreateCounter<long>(
        RetentionFailuresMetricName,
        unit: "{failure}",
        description: "Storage steps a retention or sweep pass could not finish, by step (delete, canary). The row is unchanged and a later pass retries.");

    private static readonly Counter<long> SweepRepairs = EvidgateMeter.Instance.CreateCounter<long>(
        SweepRepairsMetricName,
        unit: "{repair}",
        description: "Inconsistencies the orphan sweeper repaired, by kind (orphan_object, object_missing, upload_expired).");

    private static readonly Histogram<long> RetentionBacklog = EvidgateMeter.Instance.CreateHistogram<long>(
        RetentionBacklogMetricName,
        unit: "{artifact}",
        description: "Rows one tenant's retention run left in pending_delete. No labels.",
        advice: new InstrumentAdvice<long> { HistogramBucketBoundaries = [0, 1, 10, 100, 1_000, 10_000] });

    private static readonly Histogram<long> SweepOpenOrphans = EvidgateMeter.Instance.CreateHistogram<long>(
        SweepOpenOrphansMetricName,
        unit: "{object}",
        description: "Orphan objects one sweep found and could not remove. No labels.",
        advice: new InstrumentAdvice<long> { HistogramBucketBoundaries = [0, 1, 10, 100, 1_000, 10_000] });

    /// <summary>Records what a finished retention run left undeleted; a dry run records nothing.</summary>
    /// <param name="pendingDelete">Rows of the tenant still in <c>pending_delete</c>.</param>
    public static void RecordRetentionBacklog(long pendingDelete) => RetentionBacklog.Record(pendingDelete);

    /// <summary>Records the orphans one sweep could not remove; a dry run records nothing.</summary>
    /// <param name="open">Orphan objects still in the store.</param>
    public static void RecordSweepOpenOrphans(long open) => SweepOpenOrphans.Record(open);

    /// <summary>Counts artifacts moved to <c>deleted</c>, after the transaction that moved them commits.</summary>
    /// <param name="count">How many rows moved.</param>
    public static void RecordRetentionDeleted(int count) => RetentionObjectsDeleted.Add(count);

    /// <summary>Counts storage steps left for a later pass; an unknown step collapses to <c>other</c>.</summary>
    /// <param name="step">The closed step vocabulary: <c>delete</c>, <c>canary</c>.</param>
    /// <param name="count">How many steps failed.</param>
    public static void RecordRetentionFailure(string? step, int count = 1) =>
        RetentionFailures.Add(count, new KeyValuePair<string, object?>("step", step is "delete" or "canary" ? step : "other"));

    /// <summary>Counts sweeper repairs; an unknown kind collapses to <c>other</c>.</summary>
    /// <param name="kind">The closed kind vocabulary: <c>orphan_object</c>, <c>object_missing</c>, <c>upload_expired</c>.</param>
    /// <param name="count">How many repairs.</param>
    public static void RecordSweepRepair(string? kind, int count) =>
        SweepRepairs.Add(
            count,
            new KeyValuePair<string, object?>(
                "kind",
                kind is "orphan_object" or "object_missing" or "upload_expired" ? kind : "other"));
}
