using System.Text.Json;
using System.Text.Json.Serialization;

namespace Evidgate.Modules.Usage.Application.GateMetrics;

/// <summary>One org's counts for the G1 window; no row content and no identifier.</summary>
/// <param name="ActiveDays">UTC days of the window with a new authoring version, a generation or an import.</param>
/// <param name="CallRunIds">Call ids of the window's generations that placed a call and were not cache hits.</param>
/// <param name="CacheHitRuns">Generations served from cache.</param>
/// <param name="NoCallRuns">Finished generations that placed no call.</param>
/// <param name="CoveredCases">Live manual cases linked to a live catalog case.</param>
/// <param name="LiveCases">Live manual cases.</param>
/// <param name="ManualCaseLinks">Links from a manual case to a catalog case.</param>
/// <param name="CostMicro">Provider-measured cost of the sent calls in micro-units.</param>
/// <param name="UnmeteredCalls">Sent calls with no metered cost.</param>
/// <param name="BlockedCalls">Refused call rows.</param>
/// <param name="BlockedRuns">Run call ids whose call was refused.</param>
/// <param name="UnreconciledRuns">Run call ids with no credit settlement entry.</param>
/// <param name="ExportRows">Authoring export audit rows in the window.</param>
internal sealed record GateMetricOrgCounts(
    IReadOnlyList<DateOnly> ActiveDays,
    long CallRunIds,
    long CacheHitRuns,
    long NoCallRuns,
    long CoveredCases,
    long LiveCases,
    long ManualCaseLinks,
    long CostMicro,
    long UnmeteredCalls,
    long BlockedCalls,
    long BlockedRuns,
    long UnreconciledRuns,
    long ExportRows);

/// <summary>One row to insert through the writer definer; <c>recorded_by</c> and <c>computed_at</c> are stamped there.</summary>
internal sealed record GateMetricSnapshotWriteRow(
    Guid Id,
    string Gate,
    string Metric,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    decimal? Numerator,
    decimal? Denominator,
    decimal? Value,
    string? UnavailableReason,
    IReadOnlyDictionary<string, object?> SampleCounts,
    int MetricVersion);

/// <summary>One stored snapshot row read back through the reader definer.</summary>
internal sealed record GateMetricSnapshotReadRow(
    Guid Id,
    string Gate,
    string Metric,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    decimal? Numerator,
    decimal? Denominator,
    decimal? Value,
    string? UnavailableReason,
    JsonElement SampleCounts,
    int MetricVersion,
    DateTimeOffset ComputedAt,
    string RecordedBy);

/// <summary>Filter of one reader call over <c>evidgate.read_gate_metric_snapshots</c>.</summary>
internal sealed record GateMetricReadQuery(
    string? Gate,
    string? Metric,
    DateOnly? From,
    DateOnly? To,
    bool LatestOnly,
    DateTimeOffset? AfterComputedAt,
    Guid? AfterId,
    int Limit);
