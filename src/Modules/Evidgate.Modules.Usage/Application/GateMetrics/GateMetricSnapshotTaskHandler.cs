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
/// Platform task: pages org ids through the sweep role's definers, reads each org's counts inside that org's own
/// read-only tenant scope and keeps counts only. It writes the six G1 rows in one definer call, then the G2 row in
/// a second one. Any org failure fails the fire and writes no row of that gate, so a G2 failure keeps G1's rows.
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

        var (activity, activityFailures) = await CollectAsync(
                after => orgSource.ListAsync(window.Start, window.End, after, limit, cancellationToken),
                orgId => ReadOrgAsync(orgId, window, cancellationToken),
                limit,
                cancellationToken)
            .ConfigureAwait(false);
        ThrowIfAnyFailed(activityFailures, "g1", GateMetricVocabulary.G1Metrics);
        var rows = GateMetricCalculator.ComputeG1(window, activity);
        await WriteRowsAsync(rows, activity.Count, cancellationToken).ConfigureAwait(false);

        var (scripts, scriptFailures) = await CollectAsync(
                after => orgSource.ListScriptOrgsAsync(window.Start, window.End, after, limit, cancellationToken),
                orgId => ReadOrgScriptsAsync(orgId, window, cancellationToken),
                limit,
                cancellationToken)
            .ConfigureAwait(false);
        ThrowIfAnyFailed(scriptFailures, "g2", [GateMetricVocabulary.G2ThreeOfThreeShare]);
        await WriteRowsAsync([GateMetricCalculator.ComputeG2(window, scripts)], scripts.Count, cancellationToken)
            .ConfigureAwait(false);
    }

    private static void ThrowIfAnyFailed(List<Exception>? failures, string gate, IReadOnlyList<string> metrics)
    {
        if (failures is null)
        {
            return;
        }

        foreach (var metric in metrics)
        {
            EvidgateTelemetry.RecordGateMetricSnapshotWritten(gate, metric, "failed");
        }

        throw new AggregateException(
            string.Create(
                CultureInfo.InvariantCulture,
                $"gate metric snapshot failed for {failures.Count} org(s)"),
            failures);
    }

    private async Task<(List<T> PerOrg, List<Exception>? Failures)> CollectAsync<T>(
        Func<Guid?, Task<IReadOnlyList<Guid>>> listPage,
        Func<Guid, Task<T>> readOrg,
        int limit,
        CancellationToken cancellationToken)
    {
        var perOrg = new List<T>();
        List<Exception>? failures = null;
        Guid? after = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var orgs = await listPage(after).ConfigureAwait(false);
            if (orgs.Count == 0)
            {
                break;
            }

            foreach (var orgId in orgs)
            {
                try
                {
                    perOrg.Add(await readOrg(orgId).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    (failures ??= []).Add(exception);
                    LogOrgFailed(exception);
                }
            }

            after = orgs[^1];
            if (orgs.Count < limit)
            {
                break;
            }
        }

        return (perOrg, failures);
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

    private async Task<AuthoringScriptStabilityFacts> ReadOrgScriptsAsync(
        Guid orgId,
        GateMetricWindow window,
        CancellationToken cancellationToken)
    {
        await using var tenantScope = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);
        await using var childScope = serviceScopes.CreateAsyncScope();

        return await childScope.ServiceProvider
            .GetRequiredService<IAuthoringScriptStabilityReader>()
            .ReadAsync(orgId, window.StartUtc, window.EndUtc, cancellationToken)
            .ConfigureAwait(false);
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
            cost.CountedRuns,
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

    [LoggerMessage(EventId = 2490, Level = LogLevel.Warning, Message = "Gate metric snapshot failed for an organization")]
    private partial void LogOrgFailed(Exception exception);

    [LoggerMessage(EventId = 2491, Level = LogLevel.Error, Message = "Gate metric snapshot write failed; none of its rows were written")]
    private partial void LogWriteFailed(Exception exception);

    [LoggerMessage(EventId = 2492, Level = LogLevel.Information, Message = "Wrote {Rows} gate metric snapshot row(s) from {Orgs} org(s)")]
    private partial void LogRecomputed(int orgs, int rows);
}
