using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Evidence.Application.Deletion;

/// <summary>One tenant's part of a sweep cycle.</summary>
/// <param name="Cycle">The scheduled hour; with <paramref name="Part"/> it keys the continuation.</param>
/// <param name="Part">0 for the first task of the cycle.</param>
/// <param name="Staging">True once the listing moved on from <c>org/</c> to <c>pending/</c>.</param>
/// <param name="After">The last key listed, or null to start the prefix.</param>
internal sealed record OrphanSweepPayload(string Cycle, int Part, bool Staging, string? After);

/// <summary>
/// The sweeper of one tenant. It lists and runs its canary first: a failed listing or canary ends the task before
/// anything changes. The first part then rejects uploads that can no longer finish and re-drives stuck deletions;
/// every part reconciles listing pages with rows and hands the cursor on when the page or time budget ends.
/// </summary>
internal sealed partial class OrphanSweepTaskHandler(
    ITenantScopeFactory scopes,
    ITenantDb db,
    IAuditTrail audit,
    IObjectStorage storage,
    IObjectStorageListing listing,
    ArtifactDeletion deletion,
    OrphanSweepPage pages,
    ArtifactStoreCanary canary,
    ITaskQueueWriter tasks,
    IOutboxWriter outbox,
    IOptions<OrphanSweepOptions> options,
    TimeProvider clock,
    ILogger<OrphanSweepTaskHandler> logger) : ITransactionlessTaskHandler<OrphanSweepPayload>
{
    /// <inheritdoc />
    public string TaskType => ArtifactSweeps.OrphanTaskType;

    /// <inheritdoc />
    public async ValueTask HandleAsync(OrphanSweepPayload payload, Guid orgId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (!options.Value.Enabled)
        {
            return;
        }

        var dryRun = options.Value.DryRun;
        var deadline = clock.GetUtcNow() + ArtifactSweeps.TimeBudget;
        var cursor = (payload.Staging, payload.After);
        var page = await ListAsync(orgId, cursor, cancellationToken).ConfigureAwait(false);
        if (!await canary.PassesAsync(orgId, cancellationToken).ConfigureAwait(false))
        {
            EvidgateTelemetry.RecordRetentionFailure("canary");
            LogCanaryFailed(orgId);
            return;
        }

        await SweepAsync(orgId, payload, dryRun, deadline, cursor, page, cancellationToken).ConfigureAwait(false);
    }

    private async Task SweepAsync(
        Guid orgId,
        OrphanSweepPayload payload,
        bool dryRun,
        DateTimeOffset deadline,
        (bool Staging, string? After) cursor,
        ObjectListPage page,
        CancellationToken cancellationToken)
    {
        if (payload.Part == 0)
        {
            await ExpireUploadsAsync(orgId, dryRun, deadline, cancellationToken).ConfigureAwait(false);
            if (!dryRun)
            {
                await deletion.FinishPendingAsync(
                    orgId, Guid.Empty, clock.GetUtcNow() - ArtifactSweeps.StuckDeletionAfter, deadline, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        var tally = new SweepTally();
        (bool Staging, string? After)? next;
        try
        {
            next = await WalkAsync(orgId, cursor, page, dryRun, deadline, tally, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (!dryRun)
            {
                EvidgateTelemetry.RecordSweepOpenOrphans(tally.OpenOrphans);
            }
        }

        await RejectMissingAsync(orgId, tally, dryRun, cancellationToken).ConfigureAwait(false);
        LogSwept(orgId, dryRun, tally.Orphans, tally.Missing.Count, tally.Unknown);

        if (next is { } resume)
        {
            var part = payload.Part + 1;
            await tasks.EnqueueAsync(
                ArtifactTenantScan.TenantTask(
                    TaskType,
                    orgId,
                    payload.Cycle,
                    part,
                    new { cycle = payload.Cycle, part, staging = resume.Staging, after = resume.After }),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static string Prefix(Guid orgId, bool staging) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(staging ? "pending" : "org")}/{orgId:D}/");

    private Task<ObjectListPage> ListAsync(Guid orgId, (bool Staging, string? After) cursor, CancellationToken cancellationToken) =>
        listing.ListAsync(Prefix(orgId, cursor.Staging), cursor.After, ArtifactSweeps.ListPageSize, cancellationToken);

    /// <summary>Reconciles pages from <paramref name="cursor"/>; returns where to resume, or null when both prefixes ended.</summary>
    private async Task<(bool Staging, string? After)?> WalkAsync(
        Guid orgId,
        (bool Staging, string? After) cursor,
        ObjectListPage page,
        bool dryRun,
        DateTimeOffset deadline,
        SweepTally tally,
        CancellationToken cancellationToken)
    {
        for (var read = 1; ; read++)
        {
            var orphanStop = await pages
                .RemoveOrphansAsync(orgId, page, dryRun, deadline, tally, cancellationToken)
                .ConfigureAwait(false);
            var last = page.HasMore ? page.Objects[^1].Key : null;
            string? readyStop = null;
            if (!cursor.Staging)
            {
                // The range a page answers for: from the previous cursor to its last key, or to the prefix's end;
                // a page stopped early leaves the rest of its range for the resuming page.
                var prefix = Prefix(orgId, staging: false);
                var through = last ?? prefix + "~";
                if (orphanStop is not null && string.CompareOrdinal(orphanStop, through) < 0)
                {
                    through = orphanStop;
                }

                readyStop = await pages
                    .CheckReadyRowsAsync(orgId, page, (cursor.After ?? prefix, through), dryRun, deadline, tally, cancellationToken)
                    .ConfigureAwait(false);
            }

            var stop = Earliest(orphanStop, readyStop);
            if (stop is not null)
            {
                return (cursor.Staging, stop);
            }

            if (last is null && cursor.Staging)
            {
                return null;
            }

            cursor = last is null ? (true, null) : (cursor.Staging, last);
            if (read >= ArtifactSweeps.MaxPagesPerTask || clock.GetUtcNow() >= deadline)
            {
                return cursor;
            }

            page = await ListAsync(orgId, cursor, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The resume key that passes over neither page's unread work.</summary>
    private static string? Earliest(string? first, string? second)
    {
        if (first is null)
        {
            return second;
        }

        if (second is null)
        {
            return first;
        }

        return string.CompareOrdinal(first, second) <= 0 ? first : second;
    }

    private async Task ExpireUploadsAsync(Guid orgId, bool dryRun, DateTimeOffset deadline, CancellationToken cancellationToken)
    {
        var createdBefore = clock.GetUtcNow() - ArtifactSweeps.StaleUploadAfter;
        while (clock.GetUtcNow() < deadline)
        {
            IReadOnlyList<MovedArtifactRow> moved;
            await using (var scope = await scopes
                .BeginAsync(orgId, projectId: null, readOnlyTransaction: dryRun, cancellationToken)
                .ConfigureAwait(false))
            {
                if (dryRun)
                {
                    var stale = await db.ScalarAsync<int>(
                        ArtifactSweepSql.CountStaleUploads,
                        new { org_id = orgId, created_before = createdBefore, limit = ArtifactSweeps.CountCap },
                        cancellationToken).ConfigureAwait(false);
                    LogStaleUploads(orgId, stale);
                    return;
                }

                moved = await db.QueryAsync<MovedArtifactRow>(
                    ArtifactSweepSql.RejectStaleUploads,
                    new { org_id = orgId, created_before = createdBefore, limit = ArtifactSweeps.RowBatch },
                    cancellationToken).ConfigureAwait(false);
                await AuditRejectionsAsync(orgId, moved, ArtifactFailureCode.UploadExpired, cancellationToken)
                    .ConfigureAwait(false);
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            EvidgateTelemetry.RecordSweepRepair(ArtifactFailureCode.UploadExpired, moved.Count);
            await DropStagingAsync(orgId, moved, cancellationToken).ConfigureAwait(false);
            if (moved.Count < ArtifactSweeps.RowBatch)
            {
                return;
            }
        }
    }

    /// <summary>Best effort: a staging object that survives is an orphan a later sweep removes.</summary>
    private async Task DropStagingAsync(Guid orgId, IReadOnlyList<MovedArtifactRow> rows, CancellationToken cancellationToken)
    {
        foreach (var row in rows)
        {
            try
            {
                await storage.DeleteAsync(ArtifactKeyMinter.StagingKey(orgId, row.Id), cancellationToken).ConfigureAwait(false);
            }
            catch (ObjectStorageException exception)
            {
                LogStagingDeleteFailed(exception.Message);
                return;
            }
        }
    }

    private async Task RejectMissingAsync(Guid orgId, SweepTally tally, bool dryRun, CancellationToken cancellationToken)
    {
        if (tally.Missing.Count == 0 || dryRun)
        {
            return;
        }

        if (tally.Missing.Count > ArtifactSweeps.MissingRejectionCeiling)
        {
            EvidgateTelemetry.RecordRetentionFailure("canary");
            LogTooManyMissing(orgId, tally.Missing.Count);
            return;
        }

        var firstSeenBefore = clock.GetUtcNow() - ArtifactSweeps.AbsenceConfirmAfter;
        foreach (var ids in tally.Missing.Chunk(ArtifactSweeps.RowBatch))
        {
            await using var scope = await scopes
                .BeginAsync(orgId, projectId: null, readOnlyTransaction: false, cancellationToken)
                .ConfigureAwait(false);
            var moved = await db.QueryAsync<MovedArtifactRow>(
                ArtifactSweepSql.RejectMissing,
                new { org_id = orgId, ids, first_seen_before = firstSeenBefore },
                cancellationToken).ConfigureAwait(false);
            await AuditRejectionsAsync(orgId, moved, ArtifactFailureCode.ObjectMissing, cancellationToken)
                .ConfigureAwait(false);

            // A revision may already count a file that is now gone; the next one leaves it out.
            foreach (var row in moved)
            {
                if (row.RunId is { } runId)
                {
                    await LateArtifactTrigger.EnqueueAsync(outbox, runId, row.Id, withdrawn: true, cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            EvidgateTelemetry.RecordSweepRepair(ArtifactFailureCode.ObjectMissing, moved.Count);
        }
    }

    private async Task AuditRejectionsAsync(
        Guid orgId,
        IReadOnlyList<MovedArtifactRow> rows,
        string reason,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return;
        }

        using var unit = audit.BeginUnit();
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["reason"] = reason };
        foreach (var row in rows)
        {
            audit.Describe(new AuditObject("artifact", row.Id.ToString("D"), Metadata: metadata, ProjectId: row.ProjectId));
            audit.Record(ArtifactSweeps.RejectedBySweepAction, ArtifactSweeps.SystemActor);
        }

        await audit.FlushAsync(orgId, db, cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sweep for org {Org} (dry run {DryRun}): {Orphans} orphan objects, {Missing} rows missing twice, {Unknown} unrecognised keys left alone")]
    private partial void LogSwept(Guid org, bool dryRun, int orphans, int missing, int unknown);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sweep dry run for org {Org}: {Stale} stale uploads")]
    private partial void LogStaleUploads(Guid org, int stale);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sweep for org {Org} changed nothing: the store did not show its newest or oldest evidence. Check the bucket configuration")]
    private partial void LogCanaryFailed(Guid org);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sweep for org {Org} found {Missing} ready rows without an object and rejected none. Check the bucket configuration")]
    private partial void LogTooManyMissing(Guid org, int missing);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Staging object delete failed: {Failure}")]
    private partial void LogStagingDeleteFailed(string failure);
}
