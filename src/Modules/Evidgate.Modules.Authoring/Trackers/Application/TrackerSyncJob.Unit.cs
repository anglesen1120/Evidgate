using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>The two tenant units of a sync run: one page write (fenced and checkpointed) and the fenced finish.</summary>
internal sealed partial class TrackerSyncJob
{
    /// <summary>
    /// Commits one page unit: lock the connection, fence the sync row on this run and its selection, apply the page,
    /// store the checkpoint and flush the audit row in the same transaction. A refusal rolls the unit back and names
    /// the stop reason, so the run writes nothing more.
    /// </summary>
    private async ValueTask<Result<PageOutcome>> SinkAsync(SyncRun run, TrackerPageWrite write, CancellationToken cancellationToken)
    {
        try
        {
            return await CommitPageAsync(run, write, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return Refuse(run, "unavailable", AuthoringErrors.Unavailable());
        }
        catch (AuditBusyException)
        {
            return Refuse(run, "unavailable", AuthoringErrors.Unavailable());
        }
    }

    private async ValueTask<Result<PageOutcome>> CommitPageAsync(SyncRun run, TrackerPageWrite write, CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(run.Payload.OrgId, run.Payload.ProjectId, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        using var unit = audit.BeginUnit();
        await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);

        var state = await pageUnit
            .LockConnectionAsync(run.Payload.ProjectId, run.Payload.ConnectionId, cancellationToken)
            .ConfigureAwait(false);
        if (state != TrackerConnectionState.Active)
        {
            var reauth = state == TrackerConnectionState.NeedsReauth;
            return Refuse(run, reauth ? "needs_reauth" : "disconnected", reauth ? TrackerErrors.ReauthRequired : TrackerErrors.ConnectionNotFound);
        }

        if (await FenceAsync(run, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Refuse(run, refusal, AuthoringErrors.Unavailable());
        }

        var target = new TrackerPageTarget(
            run.Payload.OrgId, run.Payload.ProjectId, run.Payload.ConnectionId,
            MembershipId: null, run.Provider, run.Selection, SystemActor);
        var applied = await pageUnit
            .ApplyAsync(target, write.Issues, write.Pending, bounds.MaxLinksPerUnit, cancellationToken)
            .ConfigureAwait(false);
        if (!applied.IsSuccess)
        {
            run.SinkStop = SyncRunRules.ApplyReason(applied.Error!);
            return applied;
        }

        var outcome = applied.Value;
        var next = run.Counts.After(write, outcome.Tally);
        if (await CheckpointAsync(run, write, outcome, next, cancellationToken).ConfigureAwait(false) is { } stop)
        {
            return Refuse(run, stop, AuthoringErrors.Unavailable());
        }

        await audit.FlushAsync(run.Payload.OrgId, db, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);

        run.Counts = next;
        run.Cursor = write.ResumeCursor;
        run.Pending = [.. outcome.Unresolved];
        run.CommittedUnits++;
        return applied;
    }

    private async Task<string?> CheckpointAsync(
        SyncRun run, TrackerPageWrite write, PageOutcome outcome, SyncRunCounts next, CancellationToken cancellationToken)
    {
        var pendingJson = SyncPendingJson.TryWrite(outcome.Unresolved);
        if (pendingJson is null)
        {
            return "parent_overflow";
        }

        var saved = await store
            .SaveCheckpointAsync(
                run.Payload.OrgId, run.Payload.ProjectId, run.Payload.ConnectionId, run.RunId,
                write.ResumeCursor, pendingJson, next.ScanJson(), cancellationToken)
            .ConfigureAwait(false);
        if (!saved)
        {
            return "superseded";
        }

        if (write.Read > 0 || write.Issues.Count > 0)
        {
            RecordPage(run, write, outcome.Tally);
        }

        return null;
    }

    private static Result<PageOutcome> Refuse(SyncRun run, string reason, Error error)
    {
        run.SinkStop = reason;
        return Result.Failure<PageOutcome>(error);
    }

    // The sync row is locked for update, so the claim cannot change again before this unit commits.
    private async Task<string?> FenceAsync(SyncRun run, CancellationToken cancellationToken)
    {
        var fence = await store
            .FenceAsync(run.Payload.OrgId, run.Payload.ProjectId, run.Payload.ConnectionId, cancellationToken)
            .ConfigureAwait(false);
        if (fence is null || !Holds(run, fence))
        {
            return "superseded";
        }

        // A selection saved during the run closes the scan, also when the selection was changed back since.
        return fence.ScanOpen && string.Equals(fence.SelectionHash, run.Selection.Hash, StringComparison.Ordinal)
            ? null
            : "selection_changed";
    }

    // The lease stamp is the claim's generation: a redelivery that re-claimed this run id holds another one.
    private static bool Holds(SyncRun run, TrackerSyncFenceRow fence) =>
        fence.RunId == run.RunId
        && string.Equals(fence.RunState, "running", StringComparison.Ordinal)
        && fence.LeaseLive
        && fence.LeaseUntil == run.LeaseUntil;

    /// <summary>
    /// Records the run's result, trying a contended transaction again in place: the stop reason and the provider's wait
    /// exist only in memory. After the last attempt the delivery is deferred and the next one scans again.
    /// </summary>
    private async Task FinishAsync(SyncRun run, string? stop, CancellationToken cancellationToken, string? refusedToken = null)
    {
        var now = time.GetUtcNow();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (await CommitFinishAsync(run, stop, refusedToken, now, cancellationToken).ConfigureAwait(false) is { } decision)
                {
                    LogResult(run, decision, now);
                }

                return;
            }
            catch (Exception exception) when (exception is AuditBusyException
                || (exception is PostgresException postgres && AuthoringLockGuard.IsContention(postgres)))
            {
                LogFinishContended(run.Payload.ConnectionId);
                if (attempt == FinishAttempts)
                {
                    throw new TaskDeferredException(FinishRetryDelay);
                }
            }
        }
    }

    /// <summary>
    /// One short transaction, fenced on the run still holding a live claim; a superseded run writes nothing and answers
    /// null. A token the provider refused twice moves the connection to needs_reauth only while it is still the stored one.
    /// </summary>
    private async Task<SyncRunDecision?> CommitFinishAsync(
        SyncRun run, string? stop, string? refusedToken, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(run.Payload.OrgId, run.Payload.ProjectId, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        using var unit = audit.BeginUnit();
        await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);

        // Same lock order as a page unit: connection first, then the sync row.
        await pageUnit
            .LockConnectionAsync(run.Payload.ProjectId, run.Payload.ConnectionId, cancellationToken)
            .ConfigureAwait(false);
        if (!await OwnsClaimAsync(run, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        if (refusedToken is not null)
        {
            if (await MarkRefusedAsync(run, refusedToken, cancellationToken).ConfigureAwait(false))
            {
                RecordNeedsReauth(run);
            }
            else
            {
                // A reconnect or a refresh stored another pair meanwhile: the next run uses it.
                stop = "unavailable";
            }
        }

        var decision = SyncRunRules.Decide(run, stop, now);
        var removed = decision.MarkRemoved
            ? await store
                .MarkRemovedAsync(run.Payload.OrgId, run.Payload.ProjectId, run.Payload.ConnectionId, run.RunId, run.Selection.Hash, cancellationToken)
                .ConfigureAwait(false)
            : 0;
        var counts = decision.MarkRemoved ? run.Counts.WithRemoved(removed) : run.Counts;

        var finished = await store
            .FinishAsync(
                run.Payload.OrgId, run.Payload.ProjectId, run.Payload.ConnectionId, run.RunId,
                now, decision.NextAt, decision.Outcome, decision.Reason, counts.LastJson(),
                decision.ClearScan, decision.Completed, cancellationToken)
            .ConfigureAwait(false);
        if (!finished)
        {
            return null;
        }

        RecordFinish(run, decision, removed);
        await audit.FlushAsync(run.Payload.OrgId, db, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        run.Counts = counts;
        return decision;
    }

    private void LogResult(SyncRun run, SyncRunDecision decision, DateTimeOffset now)
    {
        LogFinished(
            run.Payload.ConnectionId, decision.Outcome, decision.Reason, run.Counts.Read, run.Counts.Created, run.Counts.Updated,
            run.Counts.Removed);
        if (decision.Reason == "needs_reauth")
        {
            LogNeedsReauth(run.Payload.ConnectionId);
        }
        else if (decision.Reason == "throttled")
        {
            LogThrottled(run.Payload.ConnectionId, (decision.NextAt - now).TotalSeconds);
        }
    }

    private async Task<bool> OwnsClaimAsync(SyncRun run, CancellationToken cancellationToken)
    {
        var fence = await store
            .FenceAsync(run.Payload.OrgId, run.Payload.ProjectId, run.Payload.ConnectionId, cancellationToken)
            .ConfigureAwait(false);
        return fence is not null && Holds(run, fence);
    }

    private async Task<bool> MarkRefusedAsync(SyncRun run, string refusedToken, CancellationToken cancellationToken)
    {
        var row = await tokenStore
            .LockForRefreshAsync(run.Payload.ProjectId, run.Payload.ConnectionId, cancellationToken)
            .ConfigureAwait(false);
        return row is not null
            && string.Equals(row.AccessToken, refusedToken, StringComparison.Ordinal)
            && await tokenStore
                .MarkNeedsReauthAsync(run.Payload.ProjectId, run.Payload.ConnectionId, claimId: null, cancellationToken)
                .ConfigureAwait(false);
    }

    // An interrupted or failed run must not keep the row running until the lease ends. The caller's token may be the
    // cancelled one, and a failure here leaves the lease as the backstop.
    private async Task ReleaseBestEffortAsync(SyncRun run)
    {
        try
        {
            await using var scope = await scopes
                .BeginAsync(run.Payload.OrgId, run.Payload.ProjectId, readOnlyTransaction: false, CancellationToken.None)
                .ConfigureAwait(false);
            await AuthoringLockGuard.SetLockTimeoutAsync(db, CancellationToken.None).ConfigureAwait(false);
            await store
                .ReleaseAsync(run.Payload.OrgId, run.Payload.ProjectId, run.Payload.ConnectionId, run.RunId, run.LeaseUntil, CancellationToken.None)
                .ConfigureAwait(false);
            await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogReleaseFailed(run.Payload.ConnectionId, exception.GetType().Name);
        }
    }

    private void RecordPage(SyncRun run, TrackerPageWrite write, ImportTally tally)
    {
        audit.Describe(new AuditObject(
            "tracker_connection",
            run.Payload.ConnectionId.ToString("D", CultureInfo.InvariantCulture),
            Metadata: new Dictionary<string, string>
            {
                ["provider"] = TrackerProviders.ToWire(run.Provider),
                ["run_id"] = run.RunId.ToString("D", CultureInfo.InvariantCulture),
                ["issues"] = write.Read.ToString(CultureInfo.InvariantCulture),
                ["requirements_created"] = tally.Created.ToString(CultureInfo.InvariantCulture),
                ["requirements_updated"] = tally.Updated.ToString(CultureInfo.InvariantCulture),
            },
            ProjectId: run.Payload.ProjectId));
        audit.Record("tracker.sync.page", SystemActor);
    }

    private void RecordNeedsReauth(SyncRun run)
    {
        audit.Describe(new AuditObject(
            "tracker_connection",
            run.Payload.ConnectionId.ToString("D", CultureInfo.InvariantCulture),
            Metadata: new Dictionary<string, string>
            {
                ["provider"] = TrackerProviders.ToWire(run.Provider),
                ["outcome"] = "needs_reauth",
            },
            ProjectId: run.Payload.ProjectId));
        audit.Record("tracker.connection.needs_reauth", SystemActor);
    }

    private void RecordFinish(SyncRun run, SyncRunDecision decision, int removed)
    {
        var metadata = new Dictionary<string, string>
        {
            ["run_id"] = run.RunId.ToString("D", CultureInfo.InvariantCulture),
            ["outcome"] = decision.Outcome,
            ["issues"] = run.Counts.Read.ToString(CultureInfo.InvariantCulture),
            ["count"] = removed.ToString(CultureInfo.InvariantCulture),
        };
        if (decision.Reason is not null)
        {
            metadata["reason"] = decision.Reason;
        }

        audit.Describe(new AuditObject(
            "tracker_connection",
            run.Payload.ConnectionId.ToString("D", CultureInfo.InvariantCulture),
            Metadata: metadata,
            ProjectId: run.Payload.ProjectId));
        audit.Record("tracker.sync.finish", SystemActor);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Tracker sync of connection {ConnectionId} ended {Outcome} ({Reason}): read {Read}, created {Created}, updated {Updated}, removed {Removed}")]
    private partial void LogFinished(Guid connectionId, string outcome, string? reason, int read, int created, int updated, int removed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tracker sync of connection {ConnectionId} needs reauthorization")]
    private partial void LogNeedsReauth(Guid connectionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tracker sync of connection {ConnectionId} was throttled, next run after {WaitSeconds} seconds")]
    private partial void LogThrottled(Guid connectionId, double waitSeconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tracker sync of connection {ConnectionId} could not record its finish under contention")]
    private partial void LogFinishContended(Guid connectionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tracker sync of connection {ConnectionId} could not release its interrupted run ({ErrorType})")]
    private partial void LogReleaseFailed(Guid connectionId, string errorType);
}
