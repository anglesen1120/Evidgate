using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>Payload of the <c>authoring_tracker_sync_sweep</c> task: the fire carries no input, the clock decides who is due.</summary>
internal sealed record TrackerSyncSweepPayload;

/// <summary>The schedule and batch bounds of the tracker sync sweep.</summary>
internal static class TrackerSyncSweep
{
    /// <summary>The schedule's own name; the fire key is <c>(schedule_name, fire_at)</c>, so one fire runs once.</summary>
    public const string ScheduleName = "tracker-sync-sweep";

    /// <summary>Every five minutes: a due connection waits a few minutes past its time, never a whole day.</summary>
    public const string Cron = "*/5 * * * *";

    /// <summary>Connections one keyset page reads from the due definer.</summary>
    public const int DueBatch = 100;

    /// <summary>Consent states removed per call, capped by the definer at 5 000.</summary>
    public const int ConsentBatch = 500;

    /// <summary>The schedule that fires this task on the maintenance queue.</summary>
    public static ScheduleDefinition Schedule { get; } = new(
        name: ScheduleName,
        cron: Cron,
        queue: EvidgateSweeps.MaintenanceQueue,
        taskType: TrackerSyncTasks.SweepType,
        payloadFactory: _ => "{}");
}

/// <summary>
/// Platform task that keeps the tracker tables bounded and queues the daily syncs. It first removes consent states a
/// day past expiry in batches, then walks the due connections in keyset pages: per connection it opens that org's scope,
/// claims the run as scheduled and writes the outbox task in the same transaction, so a connection is queued at most
/// once and a rolled-back org queues nothing. One failing org is collected and the sweep goes on; the fire then throws
/// one aggregate so the queue retries (a claim already taken is not re-queued and the sweep is idempotent).
/// </summary>
/// <param name="sweepStore">The sweep-role reads (due connections and consent sweep).</param>
/// <param name="scopes">Opens one short tenant scope per claimed connection.</param>
/// <param name="sync">The sync claim store, read against the open scope.</param>
/// <param name="outbox">The outbox the run task is written to inside the org scope.</param>
/// <param name="logger">Where counts and failed org ids land; never a connection's tokens or selection.</param>
internal sealed partial class TrackerSyncSweepTaskHandler(
    TrackerSyncSweepStore sweepStore,
    ITenantScopeFactory scopes,
    ITrackerSyncRequestStore sync,
    IOutboxWriter outbox,
    ILogger<TrackerSyncSweepTaskHandler> logger) : ITaskHandler<TrackerSyncSweepPayload>
{
    /// <inheritdoc />
    public string TaskType => TrackerSyncTasks.SweepType;

    /// <inheritdoc />
    public bool RequiresTenant => false;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        TrackerSyncSweepPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var removed = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = await sweepStore.ConsentSweepAsync(TrackerSyncSweep.ConsentBatch, cancellationToken).ConfigureAwait(false);
            removed += batch;
            if (batch < TrackerSyncSweep.ConsentBatch)
            {
                break;
            }
        }

        var queued = 0;
        DateTimeOffset? afterAt = null;
        Guid? afterId = null;
        List<Guid>? failedOrgIds = null;
        List<Exception>? failures = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await sweepStore.DueAsync(afterAt, afterId, TrackerSyncSweep.DueBatch, cancellationToken).ConfigureAwait(false);
            if (page.Count == 0)
            {
                break;
            }

            foreach (var due in page)
            {
                try
                {
                    queued += await QueueAsync(due, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    (failedOrgIds ??= []).Add(due.OrgId);
                    (failures ??= []).Add(exception);
                    LogConnectionFailed(due.OrgId, exception);
                }
            }

            afterAt = page[^1].DueAt;
            afterId = page[^1].ConnectionId;
            if (page.Count < TrackerSyncSweep.DueBatch)
            {
                break;
            }
        }

        if (failures is not null)
        {
            throw new AggregateException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"tracker sync sweep failed for {failures.Count} org(s): {string.Join(", ", failedOrgIds!)}"),
                failures);
        }

        LogSwept(removed, queued);
    }

    // Opens the org's own scope so RLS and the claim statement see one tenant; the claim and the outbox row commit
    // together or not at all, so a crash never queues a run whose claim was rolled back.
    private async Task<int> QueueAsync(TrackerSyncDue due, CancellationToken cancellationToken)
    {
        await using var orgScope = await scopes
            .BeginAsync(due.OrgId, due.ProjectId, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        var claimed = await TrackerSyncRequests.ClaimAndEnqueueAsync(
            sync, outbox, due.OrgId, due.ProjectId, due.ConnectionId, TrackerSyncTrigger.Scheduled, cancellationToken).ConfigureAwait(false);
        if (!claimed)
        {
            return 0;
        }

        await orgScope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return 1;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Tracker sync sweep removed {ConsentStates} consent state(s) and queued {Queued} sync run(s)")]
    private partial void LogSwept(int consentStates, int queued);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tracker sync sweep failed for org {Org}")]
    private partial void LogConnectionFailed(Guid org, Exception exception);
}
