using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Usage.Application.GateMetrics;

/// <summary>
/// Platform task: pages the orgs with in-window authoring activity through the sweep role's definer, reads each
/// org's counts inside that org's own read-only tenant scope, keeps counts only, and writes the six G1 rows in
/// one definer call after the last org. Any org failure fails the fire and writes nothing.
/// </summary>
/// <remarks>
/// <see cref="RequiresTenant"/> is <c>false</c> because the job spans tenants. The definer returns org ids and
/// nothing else; the per-org readers are scoped and resolved inside the tenant scope, so a result is only ever
/// a count crossing into the platform aggregate.
/// </remarks>
internal sealed partial class GateMetricSnapshotTaskHandler(
    IGateMetricOrgSource orgSource,
    IGateMetricSnapshotWriter writer,
    ITenantScopeFactory scopes,
    IServiceScopeFactory serviceScopes,
    TimeProvider clock,
    ILogger<GateMetricSnapshotTaskHandler> logger) : ITaskHandler<GateMetricSnapshotPayload>
{
    /// <inheritdoc />
    public string TaskType => GateMetricSweeps.TaskType;

    /// <inheritdoc />
    public bool RequiresTenant => false;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        GateMetricSnapshotPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var window = GateMetricWindow.For(clock.GetUtcNow());
        var limit = Math.Clamp(payload.OrgBatch, 1, GateMetricSweeps.OrgBatch);
        var (perOrg, failedOrgIds, failures) = await CollectOrgCountsAsync(window, limit, cancellationToken)
            .ConfigureAwait(false);

        if (failures is not null)
        {
            foreach (var metric in GateMetricVocabulary.G1Metrics)
            {
                EvidgateTelemetry.RecordGateMetricSnapshotWritten("g1", metric, "failed");
            }

            throw new AggregateException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"gate metric snapshot failed for {failures.Count} org(s): {string.Join(", ", failedOrgIds!)}"),
                failures);
        }

        var rows = GateMetricCalculator.ComputeG1(window, perOrg);
        await WriteRowsAsync(rows, perOrg.Count, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(List<GateMetricOrgCounts> PerOrg, List<Guid>? FailedOrgIds, List<Exception>? Failures)>
        CollectOrgCountsAsync(GateMetricWindow window, int limit, CancellationToken cancellationToken)
    {
        var perOrg = new List<GateMetricOrgCounts>();
        List<Guid>? failedOrgIds = null;
        List<Exception>? failures = null;
        Guid? after = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var orgs = await orgSource
                .ListAsync(window.Start, window.End, after, limit, cancellationToken)
                .ConfigureAwait(false);
            if (orgs.Count == 0)
            {
                break;
            }

            foreach (var orgId in orgs)
            {
                try
                {
                    perOrg.Add(await ReadOrgAsync(orgId, window, cancellationToken).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    (failedOrgIds ??= []).Add(orgId);
                    (failures ??= []).Add(exception);
                    LogOrgFailed(orgId, exception);
                }
            }

            after = orgs[^1];
            if (orgs.Count < limit)
            {
                break;
            }
        }

        return (perOrg, failedOrgIds, failures);
    }

    private async Task WriteRowsAsync(
        IReadOnlyList<GateMetricSnapshotWriteRow> rows,
        int orgCount,
        CancellationToken cancellationToken)
    {
        try
        {
            await writer.WriteAsync(rows, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            foreach (var row in rows)
            {
                EvidgateTelemetry.RecordGateMetricSnapshotWritten(row.Gate, row.Metric, "failed");
            }

            LogWriteFailed(exception);
            throw;
        }

        foreach (var row in rows)
        {
            EvidgateTelemetry.RecordGateMetricSnapshotWritten(row.Gate, row.Metric, "written");
        }

        LogRecomputed(orgCount, rows.Count);
    }

    private async Task<GateMetricOrgCounts> ReadOrgAsync(
        Guid orgId,
        GateMetricWindow window,
        CancellationToken cancellationToken)
    {
        await using var tenantScope = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);
        await using var childScope = serviceScopes.CreateAsyncScope();
        var provider = childScope.ServiceProvider;

        var facts = await provider
            .GetRequiredService<IAuthoringGateFactsReader>()
            .ReadAsync(orgId, window.StartUtc, window.EndUtc, cancellationToken)
            .ConfigureAwait(false);
        var cost = await provider
            .GetRequiredService<IAuthoringCallCostReader>()
            .ReadAsync(orgId, window.StartUtc, window.EndUtc, facts.CallRunIds, cancellationToken)
            .ConfigureAwait(false);
        var audit = await provider
            .GetRequiredService<IAuditActionReader>()
            .ReadAuthoringActivityAsync(orgId, window.Start, window.End, cancellationToken)
            .ConfigureAwait(false);

        var activeDays = facts.ActiveDays
            .Concat(audit.ImportDays)
            .Where(window.Contains)
            .Distinct()
            .ToList();

        return new GateMetricOrgCounts(
            activeDays,
            facts.CallRunIds.Count,
            facts.CacheHitRuns,
            facts.NoCallRuns,
            facts.CoveredCases,
            facts.LiveCases,
            facts.ManualCaseLinks,
            cost.CostMicro,
            cost.UnmeteredCalls,
            cost.BlockedCalls,
            cost.BlockedRuns,
            cost.UnreconciledRuns,
            audit.ExportRows);
    }

    [LoggerMessage(EventId = 2490, Level = LogLevel.Warning, Message = "Gate metric snapshot failed for org {Org}")]
    private partial void LogOrgFailed(Guid org, Exception exception);

    [LoggerMessage(EventId = 2491, Level = LogLevel.Error, Message = "Gate metric snapshot write failed; no snapshot was written")]
    private partial void LogWriteFailed(Exception exception);

    [LoggerMessage(EventId = 2492, Level = LogLevel.Information, Message = "Wrote {Rows} gate metric snapshot row(s) from {Orgs} org(s)")]
    private partial void LogRecomputed(int orgs, int rows);
}
