using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// Runs one claimed sync of a connection: claims the run, reads the token outside any transaction, drives the shared
/// import runner over the stored selection and records the outcome. Each page is one short tenant unit that fences on
/// the run's claim and selection before writing and stores the checkpoint with the page.
/// </summary>
internal sealed partial class TrackerSyncJob(
    ITenantScopeFactory scopes,
    ITenantDb db,
    TrackerSyncRunStore store,
    ITrackerTokenSource tokens,
    ITrackerTokenStore tokenStore,
    TrackerImportRunner runner,
    TrackerImportPageUnit pageUnit,
    IEnumerable<ITrackerImportSource> sources,
    IAuditTrail audit,
    TimeProvider time,
    ILogger<TrackerSyncJob> logger,
    TrackerImportLimits? limits = null)
{
    private const int FinishAttempts = 3;

    private static readonly TimeSpan FinishRetryDelay = TimeSpan.FromSeconds(30);

    private static readonly AuditActor SystemActor = new(AuditActorTypes.System, "system");

    private readonly TrackerImportLimits bounds = limits ?? new TrackerImportLimits { Deadline = TimeSpan.FromSeconds(240) };

    /// <summary>
    /// Runs one task delivery. A run that is finished or superseded is a silent no-op; the same run still under a live
    /// lease defers the delivery, and a run that is cancelled or fails goes back to queued for the redelivery.
    /// </summary>
    internal async Task RunAsync(TrackerSyncPayload payload, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(TrackerSyncJob));

        ArgumentNullException.ThrowIfNull(payload);

        var claim = await ClaimAsync(payload, cancellationToken).ConfigureAwait(false);
        if (claim is null)
        {
            return;
        }

        var run = new SyncRun(payload, payload.RunId, claim.Selection, claim.Cursor, claim.Pending, claim.Counts, time.GetTimestamp())
        {
            LeaseUntil = claim.LeaseUntil,
        };
        try
        {
            await ExecuteAsync(run, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            await ReleaseBestEffortAsync(run).ConfigureAwait(false);
            throw;
        }
    }

    private async Task ExecuteAsync(SyncRun run, CancellationToken cancellationToken)
    {
        var payload = run.Payload;

        var connection = await ConnectionStateAsync(payload, cancellationToken).ConfigureAwait(false);
        if (connection != TrackerConnectionState.Active)
        {
            var needsReauth = connection == TrackerConnectionState.NeedsReauth;
            await FinishAsync(run, needsReauth ? "needs_reauth" : "disconnected", cancellationToken).ConfigureAwait(false);
            return;
        }

        var token = await tokens.GetAsync(payload.OrgId, payload.ProjectId, payload.ConnectionId, rejectedToken: null, cancellationToken).ConfigureAwait(false);
        switch (token)
        {
            case TrackerTokenResult.Usable usable:
                run.Provider = usable.Provider;
                await ScanAsync(run, usable.AccessToken, cancellationToken).ConfigureAwait(false);
                return;
            case TrackerTokenResult.NeedsReauth:
                await FinishAsync(run, "needs_reauth", cancellationToken).ConfigureAwait(false);
                return;
            case TrackerTokenResult.Gone:
                await FinishAsync(run, "disconnected", cancellationToken).ConfigureAwait(false);
                return;
            default:
                await FinishAsync(run, "unavailable", cancellationToken).ConfigureAwait(false);
                return;
        }
    }

    /// <summary>Claims the run and decides whether the stored checkpoint is resumed or a new scan starts.</summary>
    private async Task<SyncRunClaim?> ClaimAsync(TrackerSyncPayload payload, CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(payload.OrgId, payload.ProjectId, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);

        var row = await store
            .ClaimAsync(payload.OrgId, payload.ProjectId, payload.ConnectionId, payload.RunId, SyncRunRules.LeaseLength, cancellationToken)
            .ConfigureAwait(false);
        if (row is null)
        {
            // This same run under a live lease is a redelivery after an interrupted attempt that could not release it:
            // answering success would drop the run, so the delivery waits for the lease to end.
            var held = await store.FenceAsync(payload.OrgId, payload.ProjectId, payload.ConnectionId, cancellationToken).ConfigureAwait(false);
            return held is { RunState: "running", LeaseLive: true, LeaseUntil: { } until } && held.RunId == payload.RunId
                ? throw new TaskDeferredException(until - time.GetUtcNow() + TimeSpan.FromSeconds(1))
                : null;
        }

        var selection = TrackerSelection.FromStored(row.Selection, row.SelectionHash);
        var stored = row.ScanFresh ? SyncRunCounts.Parse(row.ScanCounts) : null;

        // Only a fresh mid-scan checkpoint of the same selection is resumed; a changed filter, a stale scan or a scan
        // with no next page reads from the top.
        var resume = stored is not null
            && row.ScanCursor is not null
            && string.Equals(stored.SelectionHash, row.SelectionHash, StringComparison.Ordinal);
        if (!resume)
        {
            var fresh = new SyncRunCounts { SelectionHash = row.SelectionHash };
            await store
                .StartScanAsync(payload.OrgId, payload.ProjectId, payload.ConnectionId, payload.RunId, fresh.ScanJson(), cancellationToken)
                .ConfigureAwait(false);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SyncRunClaim(selection, row.LeaseUntil, null, [], fresh);
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SyncRunClaim(selection, row.LeaseUntil, row.ScanCursor, SyncPendingJson.Parse(row.ScanPending), stored!);
    }

    /// <summary>Locks the connection row in a short unit to learn whether the run may still read from it.</summary>
    private async Task<TrackerConnectionState?> ConnectionStateAsync(TrackerSyncPayload payload, CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(payload.OrgId, payload.ProjectId, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        var state = await pageUnit.LockConnectionAsync(payload.ProjectId, payload.ConnectionId, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return state;
    }

    /// <summary>
    /// Reads the selection through the runner, refreshing a refused access token once and continuing from the
    /// checkpoint. Every provider read happens with no transaction open; only page units hold one.
    /// </summary>
    private async Task ScanAsync(SyncRun run, string accessToken, CancellationToken cancellationToken)
    {
        var source = sources.FirstOrDefault(candidate => candidate.Provider == run.Provider);
        if (source is null)
        {
            await FinishAsync(run, "failed", cancellationToken).ConfigureAwait(false);
            return;
        }

        var current = accessToken;
        var refreshed = false;
        while (true)
        {
            var remaining = bounds.Deadline - time.GetElapsedTime(run.StartedAt);
            if (remaining <= TimeSpan.Zero)
            {
                await FinishAsync(run, "deadline", cancellationToken).ConfigureAwait(false);
                return;
            }

            var stop = await ReadPagesAsync(run, source, current, remaining, cancellationToken).ConfigureAwait(false);
            if (stop != "unauthorized")
            {
                await FinishAsync(run, stop, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (refreshed)
            {
                await FinishAsync(run, "unauthorized", cancellationToken, refusedToken: current).ConfigureAwait(false);
                return;
            }

            refreshed = true;
            var next = await tokens
                .GetAsync(run.Payload.OrgId, run.Payload.ProjectId, run.Payload.ConnectionId, rejectedToken: current, cancellationToken)
                .ConfigureAwait(false);
            if (next is TrackerTokenResult.Usable usable && !string.Equals(usable.AccessToken, current, StringComparison.Ordinal))
            {
                current = usable.AccessToken;
                continue;
            }

            var reason = next switch
            {
                TrackerTokenResult.NeedsReauth => "needs_reauth",
                TrackerTokenResult.Gone => "disconnected",
                TrackerTokenResult.Unavailable => "unavailable",
                _ => "unauthorized",
            };
            await FinishAsync(run, reason, cancellationToken, refusedToken: reason == "unauthorized" ? current : null)
                .ConfigureAwait(false);
            return;
        }
    }

    // One pass of the runner from the checkpoint; answers why it stopped, null at the end of the selection.
    private async Task<string?> ReadPagesAsync(
        SyncRun run, ITrackerImportSource source, string accessToken, TimeSpan remaining, CancellationToken cancellationToken)
    {
        run.SinkStop = null;
        var request = new TrackerRunRequest(
            source, accessToken, run.Selection.Filter, run.Cursor, run.Pending, run.Counts.Read, StopFlushingAtDeadline: false);
        var end = await runner
            .RunAsync(request, (write, token) => SinkAsync(run, write, token), bounds with { Deadline = remaining }, cancellationToken)
            .ConfigureAwait(false);
        run.ThrottleWait = (end.Refusal as ImportPageResult.Throttled)?.RetryAfter;
        return StopOf(run, end);
    }

    // A sink refusal names its own stop; a failed page carries the safe category; otherwise the runner's label.
    private static string? StopOf(SyncRun run, TrackerRunEnd end)
    {
        if (run.SinkStop is not null)
        {
            return run.SinkStop;
        }

        if (end.ApplyError is { } error)
        {
            return SyncRunRules.ApplyReason(error);
        }

        if (end.StopReason is not null)
        {
            return SyncRunRules.Normalize(end.StopReason);
        }

        return end.Refusal switch
        {
            ImportPageResult.Failed failed => SyncRunRules.Normalize(failed.Category),
            ImportPageResult.Throttled => "throttled",
            _ => null,
        };
    }
}
