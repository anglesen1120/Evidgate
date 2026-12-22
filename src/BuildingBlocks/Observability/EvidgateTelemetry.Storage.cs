using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>
/// What the daily storage roll-up measured. Each measurement is one project's day; no tenant, project or key is in
/// any label, so the histograms give the distribution across projects and their sum the platform total.
/// </summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Histogram of the bytes a project held at the end of a closed day.</summary>
    public const string StorageBytesStoredMetricName = "evidgate_storage_bytes_stored";

    /// <summary>Histogram of the artifacts a project held at the end of a closed day.</summary>
    public const string StorageObjectsMetricName = "evidgate_storage_objects";

    /// <summary>Counter of project roll-ups that failed.</summary>
    public const string StorageRollupFailuresMetricName = "evidgate_storage_rollup_failures_total";

    private static readonly Histogram<long> StorageBytesStored = EvidgateMeter.Instance.CreateHistogram<long>(
        StorageBytesStoredMetricName,
        unit: "By",
        description: "Bytes one project held at the end of one closed UTC day. No labels.",
        advice: new InstrumentAdvice<long>
        {
            HistogramBucketBoundaries =
                [0, 1_000_000, 10_000_000, 100_000_000, 1_000_000_000, 10_000_000_000, 100_000_000_000, 1_000_000_000_000],
        });

    private static readonly Histogram<long> StorageObjects = EvidgateMeter.Instance.CreateHistogram<long>(
        StorageObjectsMetricName,
        unit: "{artifact}",
        description: "Artifacts one project held at the end of one closed UTC day. No labels.",
        advice: new InstrumentAdvice<long>
        {
            HistogramBucketBoundaries = [0, 10, 100, 1_000, 10_000, 100_000, 1_000_000],
        });

    private static readonly Counter<long> StorageRollupFailures = EvidgateMeter.Instance.CreateCounter<long>(
        StorageRollupFailuresMetricName,
        unit: "{failure}",
        description: "Project storage roll-ups that failed; the queue retries them and a later run fills the day. No labels.");

    /// <summary>Records one project day, after the transaction that stored it commits.</summary>
    /// <param name="bytesStored">Bytes held at the end of the day.</param>
    /// <param name="objects">Artifacts held at the end of the day.</param>
    public static void RecordStorageUsage(long bytesStored, int objects)
    {
        StorageBytesStored.Record(bytesStored);
        StorageObjects.Record(objects);
    }

    /// <summary>Counts one failed project roll-up.</summary>
    public static void RecordStorageRollupFailure() => StorageRollupFailures.Add(1);
}
