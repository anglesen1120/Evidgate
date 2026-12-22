using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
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
    private static readonly AuditActor SystemActor = new(AuditActorTypes.System, "system");

    private readonly TrackerImportLimits bounds = limits ?? new TrackerImportLimits { Deadline = TimeSpan.FromSeconds(240) };

    /// <summary>Runs one task delivery; a run another worker already claimed is a silent no-op.</summary>
    internal async Task RunAsync(TrackerSyncPayload payload, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(TrackerSyncJob));

        ArgumentNullException.ThrowIfNull(payload);

        var claim = await ClaimAsync(payload, cancellationToken).ConfigureAwait(false);
        if (claim is null)
        {
            return;
        }

        var run = new SyncRun(payload, payload.RunId, claim.Selection, claim.Cursor, claim.Pending, claim.Counts, time.GetTimestamp());

        var connection = await ConnectionStateAsync(payload, cancellationToken).ConfigureAwait(false);
        if (connection != TrackerConnectionState.Active)
        {
            var needsReauth = connection == TrackerConnectionState.NeedsReauth;
            await FinishAsync(run, needsReauth ? "needs_reauth" : "disconnected", needsReauth, cancellationToken).ConfigureAwait(false);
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
                await FinishAsync(run, "needs_reauth", markNeedsReauth: true, cancellationToken).ConfigureAwait(false);
                return;
            case TrackerTokenResult.Gone:
                await FinishAsync(run, "disconnected", markNeedsReauth: false, cancellationToken).ConfigureAwait(false);
                return;
            default:
                await FinishAsync(run, "unavailable", markNeedsReauth: false, cancellationToken).ConfigureAwait(false);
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
            return null;
        }

        var selection = TrackerSelection.FromStored(row.Selection, row.SelectionHash);
        var stored = row.ScanFresh ? SyncRunCounts.Parse(row.ScanCounts) : null;

        // Only a fresh checkpoint of the same selection is resumed; a changed filter or a stale scan reads from the top.
        var resume = stored is not null && string.Equals(stored.SelectionHash, row.SelectionHash, StringComparison.Ordinal);
        if (!resume)
        {
            var fresh = new SyncRunCounts { SelectionHash = row.SelectionHash };
            await store
                .StartScanAsync(payload.OrgId, payload.ProjectId, payload.ConnectionId, payload.RunId, fresh.ScanJson(), cancellationToken)
                .ConfigureAwait(false);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SyncRunClaim(selection, null, [], fresh);
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SyncRunClaim(selection, row.ScanCursor, SyncPendingJson.Parse(row.ScanPending), stored!);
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
            await FinishAsync(run, "failed", markNeedsReauth: false, cancellationToken).ConfigureAwait(false);
            return;
        }

        var current = accessToken;
        var refreshed = false;
        while (true)
        {
            var remaining = bounds.Deadline - time.GetElapsedTime(run.StartedAt);
            if (remaining <= TimeSpan.Zero)
            {
                await FinishAsync(run, "deadline", markNeedsReauth: false, cancellationToken).ConfigureAwait(false);
                return;
            }

            run.SinkStop = null;
            var request = new TrackerRunRequest(
                source, current, run.Selection.Filter, run.Cursor, run.Pending, run.Counts.Read, StopFlushingAtDeadline: false);
            var end = await runner
                .RunAsync(request, (write, token) => SinkAsync(run, write, token), bounds with { Deadline = remaining }, cancellationToken)
                .ConfigureAwait(false);
            run.ThrottleWait = (end.Refusal as ImportPageResult.Throttled)?.RetryAfter;

            var stop = StopOf(run, end);
            if (stop != "unauthorized")
            {
                await FinishAsync(run, stop, markNeedsReauth: stop == "needs_reauth", cancellationToken).ConfigureAwait(false);
                return;
            }

            if (refreshed)
            {
                await FinishAsync(run, "unauthorized", markNeedsReauth: true, cancellationToken).ConfigureAwait(false);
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
            await FinishAsync(run, reason, markNeedsReauth: reason is "needs_reauth" or "unauthorized", cancellationToken).ConfigureAwait(false);
            return;
        }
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
