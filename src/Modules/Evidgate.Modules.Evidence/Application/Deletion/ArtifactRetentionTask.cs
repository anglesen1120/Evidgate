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
internal sealed record ArtifactRetentionPayload(string Cycle, int Part, Guid? After);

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

        var deadline = now + ArtifactSweeps.TimeBudget;
        var (marked, markedAll) = await MarkDueAsync(orgId, now, deadline, cancellationToken).ConfigureAwait(false);
        var pass = await deletion
            .FinishPendingAsync(orgId, payload.After ?? Guid.Empty, markedBefore: null, deadline, cancellationToken)
            .ConfigureAwait(false);
        var (purge, purgedAll) = pass.Cursor is null
            ? await PurgeAsync(orgId, now, deadline, cancellationToken).ConfigureAwait(false)
            : (new MetadataPurge(0, 0), false);

        LogDone(orgId, marked, pass.Deleted, purge.Removed, purge.Referenced);
        if (!markedAll || pass.Cursor is not null || !purgedAll)
        {
            var next = payload.Part + 1;
            await tasks.EnqueueAsync(
                ArtifactTenantScan.TenantTask(
                    TaskType, orgId, payload.Cycle, next, new { cycle = payload.Cycle, part = next, after = pass.Cursor }),
                cancellationToken).ConfigureAwait(false);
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
}
