using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Evidence.Application.Deletion;

internal sealed record SweptRow(Guid Id, string State, string ObjectKey, string? FailureCode);

internal sealed record ReadyRow(Guid Id, Guid ProjectId, string ObjectKey, DateTimeOffset? ObjectAbsentAt);

/// <summary>What the pages of one task have established so far.</summary>
internal sealed class SweepTally
{
    /// <summary>Rows missing for the second time, rejected at the end of the task.</summary>
    public List<Guid> Missing { get; } = [];

    public int Orphans { get; set; }

    /// <summary>Found orphans this part could not confirm removed: delete refused, object still present or absent unverified.</summary>
    public int OpenOrphans { get; set; }

    public int Unknown { get; set; }
}

/// <summary>
/// Reconciles one listing page with the tenant's rows, both ways: an old object no live row accounts for is deleted,
/// and a ready row the page should have listed but did not is checked with <c>HEAD</c>. No transaction is open
/// during a storage call.
/// </summary>
internal sealed partial class OrphanSweepPage(
    ITenantScopeFactory scopes,
    ITenantDb db,
    IAuditTrail audit,
    ArtifactStoreCanary canary,
    ArtifactDeletion deletion,
    TimeProvider clock,
    ILogger<OrphanSweepPage> logger)
{
    private const int AuditAttempts = 3;

    private const int ReadyRowLimit = 2 * ArtifactSweeps.ListPageSize;

    /// <summary>
    /// Deletes the page's orphans: unaccounted objects older than the grace period, under this tenant only. Answers
    /// the last listed key it fully examined when the deadline stopped it before the page ended, otherwise null.
    /// </summary>
    public async Task<string?> RemoveOrphansAsync(
        Guid orgId,
        ObjectListPage page,
        bool dryRun,
        DateTimeOffset deadline,
        SweepTally tally,
        CancellationToken cancellationToken)
    {
        var minted = Minted(orgId, page, tally);
        if (minted.Count == 0)
        {
            return null;
        }

        var rows = await RowsAsync(orgId, minted.Select(item => item.Id).Distinct().ToList(), cancellationToken)
            .ConfigureAwait(false);
        var removed = new List<Guid>();
        string? stopAfter;
        try
        {
            stopAfter = await WalkOrphansAsync(
                orgId,
                minted,
                rows,
                clock.GetUtcNow() - ArtifactSweeps.OrphanGrace,
                dryRun,
                deadline,
                tally,
                removed,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // A deleted object is never listed again, so its record is written even when the pass is cancelled or fails.
            using var grace = new CancellationTokenSource(ArtifactSweeps.AuditGrace);
            await AuditOrphansAsync(orgId, removed, grace.Token).ConfigureAwait(false);
        }

        return stopAfter;
    }

    private async Task<string?> WalkOrphansAsync(
        Guid orgId,
        List<(ListedObject Listed, Guid Id)> minted,
        Dictionary<Guid, SweptRow> rows,
        DateTimeOffset cutoff,
        bool dryRun,
        DateTimeOffset deadline,
        SweepTally tally,
        List<Guid> removed,
        CancellationToken cancellationToken)
    {
        var examined = 0;
        string? lastExamined = null;
        foreach (var (listed, id) in minted)
        {
            if (examined > 0 && clock.GetUtcNow() >= deadline)
            {
                return lastExamined;
            }

            examined++;
            lastExamined = listed.Key;
            if (IsAccountedFor(rows.GetValueOrDefault(id), listed.Key) || listed.LastModified > cutoff)
            {
                continue;
            }

            // The page may predate a deletion made since it was listed; only an object still there is a repair.
            if (!dryRun && await canary.ProbeAsync(listed.Key, cancellationToken).ConfigureAwait(false) != true)
            {
                continue;
            }

            tally.Orphans++;
            if (!dryRun)
            {
                await DeleteOrphanAsync(orgId, listed.Key, id, tally, removed, cancellationToken).ConfigureAwait(false);
            }
        }

        return null;
    }

    private async Task DeleteOrphanAsync(
        Guid orgId,
        string key,
        Guid id,
        SweepTally tally,
        List<Guid> removed,
        CancellationToken cancellationToken)
    {
        tally.OpenOrphans++;
        var outcome = await deletion.RemoveObjectAsync(key, cancellationToken).ConfigureAwait(false);
        if (outcome is ObjectRemoval.Gone or ObjectRemoval.Unverified)
        {
            removed.Add(id);
        }

        if (outcome == ObjectRemoval.Gone)
        {
            tally.OpenOrphans--;
        }

        if (removed.Count >= ArtifactSweeps.OrphanAuditBatch)
        {
            await AuditOrphansAsync(orgId, removed, cancellationToken).ConfigureAwait(false);
            removed.Clear();
        }
    }

    private static List<(ListedObject Listed, Guid Id)> Minted(Guid orgId, ObjectListPage page, SweepTally tally)
    {
        var minted = new List<(ListedObject, Guid)>(page.Objects.Count);
        foreach (var listed in page.Objects)
        {
            if (ArtifactKeyMinter.TryParse(listed.Key, orgId, out var id))
            {
                minted.Add((listed, id));
            }
            else
            {
                tally.Unknown++;
            }
        }

        return minted;
    }

    /// <summary>
    /// Checks the ready rows whose keys fall in <c>(after, through]</c>: listed ones are present, the rest are asked
    /// for with <c>HEAD</c>. A first "absent" is recorded; a later one collects the row for rejection. Answers the
    /// last row key it fully checked when the deadline or the row cap stopped it early, otherwise null.
    /// </summary>
    public async Task<string?> CheckReadyRowsAsync(
        Guid orgId,
        ObjectListPage page,
        (string After, string Through) range,
        bool dryRun,
        DateTimeOffset deadline,
        SweepTally tally,
        CancellationToken cancellationToken)
    {
        var rows = await ReadyRowsAsync(orgId, range, cancellationToken).ConfigureAwait(false);
        var listed = page.Objects.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        var seen = new List<Guid>();
        var firstAbsent = new List<Guid>();
        var stopAfter = await InspectReadyRowsAsync(
            rows, listed, deadline, tally, seen, firstAbsent, cancellationToken).ConfigureAwait(false);
        if (!dryRun)
        {
            await MarkSightingsAsync(orgId, seen, firstAbsent, cancellationToken).ConfigureAwait(false);
        }

        return stopAfter;
    }

    private async Task<string?> InspectReadyRowsAsync(
        IReadOnlyList<ReadyRow> rows,
        HashSet<string> listed,
        DateTimeOffset deadline,
        SweepTally tally,
        List<Guid> seen,
        List<Guid> firstAbsent,
        CancellationToken cancellationToken)
    {
        var confirmedBefore = clock.GetUtcNow() - ArtifactSweeps.AbsenceConfirmAfter;
        var handled = 0;
        string? lastHandled = null;
        foreach (var row in rows)
        {
            bool? present = listed.Contains(row.ObjectKey) ? true : null;
            if (present is null && handled > 0 && clock.GetUtcNow() >= deadline)
            {
                return lastHandled;
            }

            if (present is null)
            {
                present = await canary.ProbeAsync(row.ObjectKey, cancellationToken).ConfigureAwait(false);
            }

            handled++;
            lastHandled = row.ObjectKey;
            ClassifyReadyRow(row, present, confirmedBefore, seen, firstAbsent, tally);
        }

        // The query caps the rows per page; rows beyond the cap wait for the next page starting at the last one read.
        return handled > 0 && rows.Count >= ReadyRowLimit ? lastHandled : null;
    }

    private static void ClassifyReadyRow(
        ReadyRow row,
        bool? present,
        DateTimeOffset confirmedBefore,
        List<Guid> seen,
        List<Guid> firstAbsent,
        SweepTally tally)
    {
        if (present == true && row.ObjectAbsentAt is not null)
        {
            seen.Add(row.Id);
        }
        else if (present == false)
        {
            if (row.ObjectAbsentAt is null)
            {
                firstAbsent.Add(row.Id);
            }
            else if (row.ObjectAbsentAt <= confirmedBefore)
            {
                tally.Missing.Add(row.Id);
            }
        }
    }

    /// <summary>
    /// A row accounts for an object while an upload may still produce it, or while the row is evidence or waiting for
    /// deletion under exactly that key. So does a row rejected as missing: an object that turns up afterwards means
    /// the store was wrong or incomplete, and it is kept. Any other rejected or deleted row's object is a leftover.
    /// </summary>
    private static bool IsAccountedFor(SweptRow? row, string key) =>
        row is not null
        && (row.State is ArtifactState.PendingUpload or ArtifactState.Uploaded
            || ((row.State is ArtifactState.Ready or ArtifactState.PendingDelete
                    || string.Equals(row.FailureCode, ArtifactFailureCode.ObjectMissing, StringComparison.Ordinal))
                && string.Equals(row.ObjectKey, key, StringComparison.Ordinal)));

    private async Task<Dictionary<Guid, SweptRow>> RowsAsync(Guid orgId, List<Guid> ids, CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);
        var rows = await db.QueryAsync<SweptRow>(ArtifactSweepSql.ReadByIds, new { org_id = orgId, ids }, cancellationToken)
            .ConfigureAwait(false);
        return rows.ToDictionary(row => row.Id);
    }

    private async Task<IReadOnlyList<ReadyRow>> ReadyRowsAsync(
        Guid orgId,
        (string After, string Through) range,
        CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);
        return await db.QueryAsync<ReadyRow>(
            ArtifactSweepSql.ReadReadyInRange,
            new { org_id = orgId, after = range.After, through = range.Through, limit = ReadyRowLimit },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task MarkSightingsAsync(
        Guid orgId,
        List<Guid> seen,
        List<Guid> firstAbsent,
        CancellationToken cancellationToken)
    {
        if (seen.Count == 0 && firstAbsent.Count == 0)
        {
            return;
        }

        await using var scope = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        if (seen.Count > 0)
        {
            await db.ExecuteAsync(ArtifactSweepSql.ClearAbsent, new { org_id = orgId, ids = seen }, cancellationToken)
                .ConfigureAwait(false);
        }

        if (firstAbsent.Count > 0)
        {
            await db.ExecuteAsync(
                ArtifactSweepSql.MarkAbsent,
                new { org_id = orgId, ids = firstAbsent, now = clock.GetUtcNow() },
                cancellationToken).ConfigureAwait(false);
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A busy audit chain is retried: nothing else will ever record these deletions.</summary>
    private async Task AuditOrphansAsync(Guid orgId, List<Guid> removed, CancellationToken cancellationToken)
    {
        if (removed.Count == 0)
        {
            return;
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await WriteOrphanAuditsAsync(orgId, removed, cancellationToken).ConfigureAwait(false);
                EvidgateTelemetry.RecordSweepRepair("orphan_object", removed.Count);
                return;
            }
            catch (AuditBusyException) when (attempt < AuditAttempts)
            {
                LogAuditBusy(attempt);
            }
        }
    }

    private async Task WriteOrphanAuditsAsync(Guid orgId, List<Guid> removed, CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        using var unit = audit.BeginUnit();
        foreach (var id in removed)
        {
            audit.Describe(new AuditObject("artifact", id.ToString("D")));
            audit.Record(ArtifactSweeps.SweptOrphanAction, ArtifactSweeps.SystemActor);
        }

        await audit.FlushAsync(orgId, db, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The audit chain was busy (attempt {Attempt}); retrying the sweep's deletion records")]
    private partial void LogAuditBusy(int attempt);
}
