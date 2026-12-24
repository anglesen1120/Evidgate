using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>What CI case registrations did and how large they were. No tenant, project, path or name in any label.</summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Counter of registration requests by result.</summary>
    public const string CatalogRegistrationsMetricName = "evidgate_catalog_registrations_total";

    /// <summary>Histogram of the files of one accepted push.</summary>
    public const string CatalogPushFilesMetricName = "evidgate_catalog_push_files";

    /// <summary>Histogram of the source bytes of one accepted push.</summary>
    public const string CatalogPushBytesMetricName = "evidgate_catalog_push_bytes";

    private static readonly Counter<long> CatalogRegistrations = EvidgateMeter.Instance.CreateCounter<long>(
        CatalogRegistrationsMetricName,
        unit: "{request}",
        description: "CI case registration requests, by result (registered, unchanged, conflicts, refused, busy).");

    private static readonly Histogram<long> CatalogPushFiles = EvidgateMeter.Instance.CreateHistogram<long>(
        CatalogPushFilesMetricName,
        unit: "{file}",
        description: "Files of one accepted case registration. No labels.",
        advice: new InstrumentAdvice<long> { HistogramBucketBoundaries = [1, 10, 100, 500, 1_000, 5_000] });

    private static readonly Histogram<long> CatalogPushBytes = EvidgateMeter.Instance.CreateHistogram<long>(
        CatalogPushBytesMetricName,
        unit: "By",
        description: "Source bytes of one accepted case registration. No labels.",
        advice: new InstrumentAdvice<long> { HistogramBucketBoundaries = [1_024, 65_536, 262_144, 1_048_576, 4_194_304, 16_777_216] });

    /// <summary>Counts one request; an unknown result collapses to <c>other</c>.</summary>
    /// <param name="result">The closed vocabulary: <c>registered</c>, <c>unchanged</c>, <c>conflicts</c>, <c>refused</c>, <c>busy</c>.</param>
    public static void RecordCatalogRegistration(string? result) =>
        CatalogRegistrations.Add(
            1,
            new KeyValuePair<string, object?>(
                "result",
                result is "registered" or "unchanged" or "conflicts" or "refused" or "busy" ? result : "other"));

    /// <summary>Records the size of an accepted push.</summary>
    /// <param name="files">Files sent.</param>
    /// <param name="bytes">UTF-8 bytes of their text.</param>
    public static void RecordCatalogPushSize(int files, long bytes)
    {
        CatalogPushFiles.Record(files);
        CatalogPushBytes.Record(bytes);
    }
}
