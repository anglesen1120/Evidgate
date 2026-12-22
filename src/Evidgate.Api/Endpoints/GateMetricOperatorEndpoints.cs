using System.Globalization;
using System.Text.Json;
using Evidgate.Api.OperatorIngress;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Usage.Application.GateMetrics;
using Microsoft.AspNetCore.Mvc;

namespace Evidgate.Api.Endpoints;

/// <summary>
/// The operator's read of the phase-gate metrics: one keyset page of stored snapshots and one gate's newest
/// snapshot per metric with its phase gate clauses. Both sit on the operator ingress, are excluded from the served
/// OpenAPI document, the SDK and the permission catalogue, and call the reader directly rather than through
/// the Mediator pipeline.
/// </summary>
internal static class GateMetricOperatorEndpoints
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 200;

    /// <summary>Maps the gate metric operator routes, excluded from the OpenAPI document.</summary>
    /// <param name="app">The host's application.</param>
    internal static void MapGateMetricOperatorEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/internal/operator")
            .ExcludeFromDescription()
            // Aggregates over every tenant act on no single one, so they are not the tenant-scoped class.
            .RequireOperatorAccess(OperatorAccess.PlatformCommand)
            .AddEndpointFilter<ResultEndpointFilter>();

        group.MapGet("/gate-metrics", ListAsync);
        group.MapGet("/gate-metrics/{gate}/latest", LatestAsync);
    }

    private static async Task<Result<GateMetricSnapshotPage>> ListAsync(
        string? gate,
        string? metric,
        [FromQuery(Name = "from")] string? fromDate,
        [FromQuery(Name = "to")] string? toDate,
        string? cursor,
        string? limit,
        GateMetricSnapshotReader reader,
        CancellationToken cancellationToken)
    {
        var refusal = TryBuildListQuery(gate, metric, fromDate, toDate, cursor, limit, out var query);
        if (refusal is not null)
        {
            return Result.Failure<GateMetricSnapshotPage>(refusal);
        }

        var rows = await reader.ReadAsync(query!, cancellationToken).ConfigureAwait(false);
        EvidgateTelemetry.RecordGateMetricRead(string.IsNullOrEmpty(gate) ? "all" : gate);

        var nextCursor = rows.Count > 0 && rows.Count == query!.Limit
            ? KeysetCursor.EncodeDescending(rows[^1].ComputedAt, rows[^1].Id)
            : null;

        return Result.Success(new GateMetricSnapshotPage(rows.Select(ToView).ToList(), nextCursor));
    }

    private static Error? TryBuildListQuery(
        string? gate,
        string? metric,
        string? fromDate,
        string? toDate,
        string? cursor,
        string? limit,
        out GateMetricReadQuery? query)
    {
        query = null;
        if (!string.IsNullOrEmpty(gate) && !GateMetricVocabulary.IsGate(gate))
        {
            return InvalidError("gate", "unknown");
        }

        if (!string.IsNullOrEmpty(metric) && !GateMetricVocabulary.IsMetric(metric))
        {
            return InvalidError("metric", "unknown");
        }

        if (!TryParseDate(fromDate, out var from))
        {
            return InvalidError("from", "date");
        }

        if (!TryParseDate(toDate, out var to))
        {
            return InvalidError("to", "date");
        }

        if (from.HasValue && to.HasValue && from > to)
        {
            return InvalidError("from", "range");
        }

        if (!TryParseLimit(limit, out var pageSize))
        {
            return InvalidError("limit", "range");
        }

        if (!TryParseCursor(cursor, out var afterTs, out var afterId))
        {
            return InvalidError("cursor", "invalid");
        }

        query = new GateMetricReadQuery(
            string.IsNullOrEmpty(gate) ? null : gate,
            string.IsNullOrEmpty(metric) ? null : metric,
            from,
            to,
            LatestOnly: false,
            afterTs,
            afterId,
            pageSize);
        return null;
    }

    private static bool TryParseLimit(string? limit, out int pageSize)
    {
        pageSize = DefaultLimit;
        if (string.IsNullOrEmpty(limit))
        {
            return true;
        }

        return int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out pageSize)
            && pageSize >= 1
            && pageSize <= MaxLimit;
    }

    private static bool TryParseCursor(string? cursor, out DateTimeOffset? afterTs, out Guid? afterId)
    {
        afterTs = null;
        afterId = null;
        if (string.IsNullOrEmpty(cursor))
        {
            return true;
        }

        if (!KeysetCursor.TryDecodeDescending(cursor, out var timestamp, out var id))
        {
            return false;
        }

        afterTs = timestamp;
        afterId = id;
        return true;
    }

    private static async Task<Result<GateMetricReport>> LatestAsync(
        string gate,
        GateMetricSnapshotReader reader,
        CancellationToken cancellationToken)
    {
        if (!GateMetricVocabulary.IsGate(gate))
        {
            return Result.Failure<GateMetricReport>(Error.NotFound("no gate metric report for that gate"));
        }

        var rows = await reader
            .ReadAsync(
                new GateMetricReadQuery(
                    gate,
                    null,
                    null,
                    null,
                    LatestOnly: true,
                    null,
                    null,
                    MaxLimit),
                cancellationToken)
            .ConfigureAwait(false);

        EvidgateTelemetry.RecordGateMetricRead(gate);

        var latest = rows.Where(row => string.Equals(row.Gate, gate, StringComparison.Ordinal)).ToList();
        DateTimeOffset? computedAt = latest.Count == 0 ? null : latest.Max(row => row.ComputedAt);
        var clauses = GateMetricClauses.For(gate, latest);
        return Result.Success(new GateMetricReport(
            gate,
            latest.Select(ToView).ToList(),
            computedAt,
            clauses));
    }

    private static bool TryParseDate(string? value, out DateOnly? date)
    {
        date = null;
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return false;
        }

        date = parsed;
        return true;
    }

    private static Error InvalidError(string path, string reason) =>
        Error.Invalid(
            "the gate metric filter is invalid",
            [new ErrorDetail(path, reason)]);

    private static GateMetricSnapshotView ToView(GateMetricSnapshotReadRow row) =>
        new(
            row.Gate,
            row.Metric,
            new GateMetricPeriod(row.PeriodStart, row.PeriodEnd),
            row.Numerator,
            row.Denominator,
            row.Value,
            row.UnavailableReason,
            row.SampleCounts,
            row.MetricVersion,
            row.ComputedAt);
}

/// <summary>The snapshot's half-open period.</summary>
internal sealed record GateMetricPeriod(DateOnly Start, DateOnly End);

/// <summary>One stored snapshot as the operator read returns it.</summary>
internal sealed record GateMetricSnapshotView(
    string Gate,
    string Metric,
    GateMetricPeriod Period,
    decimal? Numerator,
    decimal? Denominator,
    decimal? Value,
    string? UnavailableReason,
    JsonElement SampleCounts,
    int MetricVersion,
    DateTimeOffset ComputedAt);

/// <summary>One keyset page of snapshots, newest first.</summary>
internal sealed record GateMetricSnapshotPage(IReadOnlyList<GateMetricSnapshotView> Items, string? NextCursor);

/// <summary>One gate's newest snapshot per metric, its clauses and when the newest row was computed.</summary>
internal sealed record GateMetricReport(
    string Gate,
    IReadOnlyList<GateMetricSnapshotView> Metrics,
    DateTimeOffset? ComputedAt,
    IReadOnlyList<GateMetricClause> Clauses);
