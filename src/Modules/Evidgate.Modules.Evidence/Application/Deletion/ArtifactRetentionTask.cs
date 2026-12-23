using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Application.Retention;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Evidence.Application.Deletion;

/// <summary>One tenant's part of a retention cycle.</summary>
/// <param name="Cycle">The scheduled day; with <paramref name="Part"/> it keys the continuation.</param>
/// <param name="Part">0 for the first task of the cycle.</param>
/// <param name="After">The last pending-deletion id an earlier part reached.</param>
/// <param name="Tried">An earlier part attempted a deletion.</param>
/// <param name="Confirmed">An earlier part saw the store confirm one.</param>
/// <param name="PassEnded">An earlier part marked everything due and reached the end of the pending rows.</param>
internal sealed record ArtifactRetentionPayload(
    string Cycle,
    int Part,
    Guid? After,
    bool Tried = false,
    bool Confirmed = false,
    bool PassEnded = false);

/// <summary>
/// The retention job of one tenant: mark what is due <c>pending_delete</c>, finish every pending deletion (a secret
/// rejection's at once), then remove expired metadata rows. It writes no run, revision or decision row. Work left
/// when the time budget ends goes to a continuation task.
/// </summary>
internal sealed partial class ArtifactRetentionTaskHandler(
    ITenantScopeFactory scopes,
    ITenantDb db,
    ArtifactDeletion deletion,
    ArtifactSweepStore store,
    ArtifactStoreCanary canary,
    ITaskQueueWriter tasks,
    IOptions<RetentionJobOptions> options,
    IOptionsMonitor<RetentionLimits> limits,
    TimeProvider clock,
    ILogger<ArtifactRetentionTaskHandler> logger) : ITransactionlessTaskHandler<ArtifactRetentionPayload>
{
    /// <inheritdoc />
    public string TaskType => ArtifactSweeps.RetentionTaskType;

    /// <inheritdoc />
    public async ValueTask HandleAsync(ArtifactRetentionPayload payload, Guid orgId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (!options.Value.Enabled)
        {
            return;
        }

        var now = clock.GetUtcNow();
        if (options.Value.DryRun)
        {
            await ReportAsync(orgId, now, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!await canary.PassesAsync(orgId, cancellationToken).ConfigureAwait(false))
        {
            EvidgateTelemetry.RecordRetentionFailure("canary");
            LogCanaryFailed(orgId);
            await RecordBacklogAsync(orgId, cancellationToken).ConfigureAwait(false);
            return;
        }

        bool continued;
        try
        {
            continued = await WorkAsync(orgId, now, payload, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            await TryRecordBacklogAsync(orgId).ConfigureAwait(false);
            throw;
        }

        if (!continued)
        {
            await RecordBacklogAsync(orgId, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Does the run's work; answers true when a continuation task was enqueued.</summary>
    private async Task<bool> WorkAsync(
        Guid orgId,
        DateTimeOffset now,
        ArtifactRetentionPayload payload,
        CancellationToken cancellationToken)
    {
        var deadline = now + ArtifactSweeps.TimeBudget;
        var (marked, markedAll) = await MarkDueAsync(orgId, now, deadline, cancellationToken).ConfigureAwait(false);
        // Restarting an ended pass would let a slow refusing store spend every part on the same rows and never finish.
        var pass = payload.PassEnded && marked == 0
            ? new PendingDeletionPass(0, 0, 0, null)
            : await deletion
                .FinishPendingAsync(orgId, payload.After ?? Guid.Empty, markedBefore: null, deadline, cancellationToken)
                .ConfigureAwait(false);
        var (purge, purgedAll) = pass.Cursor is null
            ? await PurgeAsync(orgId, now, deadline, cancellationToken).ConfigureAwait(false)
            : (new MetadataPurge(0, 0), false);

        LogDone(orgId, marked, pass.Deleted, purge.Removed, purge.Referenced);
        var tried = payload.Tried || pass.Attempted > 0;
        var confirmed = payload.Confirmed || pass.Verified > 0;
        if (markedAll && pass.Cursor is null && purgedAll)
        {
            // A store that refuses every delete leaves rows pending with warnings only; fail so the queue retries and an operator sees it.
            // Only once the whole run is done: a cut part must still hand over, or the rows behind a refusing block are never tried.
            return tried && !confirmed
                ? throw new InvalidOperationException("retention attempted deletions and the store confirmed none of them gone")
                : false;
        }

        var next = payload.Part + 1;
        await tasks.EnqueueAsync(
            ArtifactTenantScan.TenantTask(
                TaskType,
                orgId,
                payload.Cycle,
                next,
                new { cycle = payload.Cycle, part = next, after = pass.Cursor, tried, confirmed, passEnded = markedAll && pass.Cursor is null }),
            cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task RecordBacklogAsync(Guid orgId, CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);
        var pending = await db.ScalarAsync<int>(
            ArtifactSweepSql.CountPendingDelete,
            new { org_id = orgId, limit = ArtifactSweeps.CountCap },
            cancellationToken).ConfigureAwait(false);
        EvidgateTelemetry.RecordRetentionBacklog(pending);
    }

    /// <summary>A failure path keeps the original exception even when the backlog read cannot run.</summary>
    private async Task TryRecordBacklogAsync(Guid orgId)
    {
        try
        {
            await RecordBacklogAsync(orgId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogBacklogFailed(orgId, exception.Message);
        }
    }

    private async Task<(int Marked, bool Complete)> MarkDueAsync(
        Guid orgId,
        DateTimeOffset now,
        DateTimeOffset deadline,
        CancellationToken cancellationToken)
    {
        var total = 0;
        while (clock.GetUtcNow() < deadline)
        {
            await using var scope = await scopes
                .BeginAsync(orgId, projectId: null, readOnlyTransaction: false, cancellationToken)
                .ConfigureAwait(false);
            var marked = await db.ExecuteAsync(
                ArtifactSweepSql.MarkDue,
                DueParameters(orgId, now, ArtifactSweeps.RowBatch),
                cancellationToken).ConfigureAwait(false);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            total += marked;
            if (marked < ArtifactSweeps.RowBatch)
            {
                return (total, true);
            }
        }

        return (total, false);
    }

    private async Task<(MetadataPurge Purge, bool Complete)> PurgeAsync(
        Guid orgId,
        DateTimeOffset now,
        DateTimeOffset deadline,
        CancellationToken cancellationToken)
    {
        var removed = 0;
        var referenced = 0;
        while (clock.GetUtcNow() < deadline)
        {
            var batch = await store.PurgeMetadataAsync(
                orgId, limits.CurrentValue.DefaultMetadataDays, now, ArtifactSweeps.RowBatch, dryRun: false, cancellationToken)
                .ConfigureAwait(false);
            removed += batch.Removed;
            referenced = batch.Referenced;
            if (batch.Removed < ArtifactSweeps.RowBatch)
            {
                return (new MetadataPurge(removed, referenced), true);
            }
        }

        return (new MetadataPurge(removed, referenced), false);
    }

    /// <summary>The dry run: counts, each capped at one batch for the purge and at the count cap for the rest.</summary>
    private async Task ReportAsync(Guid orgId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        int due;
        int pending;
        await using (await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false))
        {
            due = await db.ScalarAsync<int>(
                ArtifactSweepSql.CountDue, DueParameters(orgId, now, ArtifactSweeps.CountCap), cancellationToken)
                .ConfigureAwait(false);
            pending = await db.ScalarAsync<int>(
                ArtifactSweepSql.CountPendingDelete,
                new { org_id = orgId, limit = ArtifactSweeps.CountCap },
                cancellationToken).ConfigureAwait(false);
        }

        var purge = await store.PurgeMetadataAsync(
            orgId, limits.CurrentValue.DefaultMetadataDays, now, ArtifactSweeps.RowBatch, dryRun: true, cancellationToken)
            .ConfigureAwait(false);
        LogDryRun(orgId, due, pending, purge.Removed, purge.Referenced);
    }

    private object DueParameters(Guid orgId, DateTimeOffset now, int limit) =>
        new
        {
            org_id = orgId,
            now,
            default_days = limits.CurrentValue.DefaultArtifactDays,
            reprocess_since = now - ArtifactSweeps.ReprocessHoldsFor,
            limit,
        };

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention for org {Org}: {Marked} marked, {Deleted} objects deleted, {Purged} rows purged, {Referenced} expired rows kept as referenced")]
    private partial void LogDone(Guid org, int marked, int deleted, int purged, int referenced);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention dry run for org {Org}: {Due} due, {Pending} pending deletion, {Purgeable} rows purgeable, {Referenced} expired rows kept as referenced")]
    private partial void LogDryRun(Guid org, int due, int pending, int purgeable, int referenced);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Retention for org {Org} changed nothing: the store did not show its newest or oldest evidence. Check the bucket configuration")]
    private partial void LogCanaryFailed(Guid org);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Retention for org {Org} could not record its pending-delete backlog: {Failure}")]
    private partial void LogBacklogFailed(Guid org, string failure);
}
