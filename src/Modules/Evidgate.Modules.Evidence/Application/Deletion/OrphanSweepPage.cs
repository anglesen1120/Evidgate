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
    IObjectStorage storage,
    ArtifactDeletion deletion,
    TimeProvider clock,
    ILogger<OrphanSweepPage> logger)
{
    private const int AuditAttempts = 3;

    /// <summary>
    /// Whether the store may be believed for this tenant: it holds one of the tenant's newest ready objects and one of
    /// its oldest, or the tenant has none. A wrong, emptied or half-copied bucket looks exactly like lost evidence,
    /// and a failed call is not an answer, so all say no and the sweep then changes nothing.
    /// </summary>
    public async Task<bool> PassesCanaryAsync(Guid orgId, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> newest;
        IReadOnlyList<string> oldest;
        await using (await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false))
        {
            var parameters = new { org_id = orgId, limit = ArtifactSweeps.CanaryRows };
            newest = await db.QueryAsync<string>(ArtifactSweepSql.ReadNewestKeys, parameters, cancellationToken)
                .ConfigureAwait(false);
            oldest = await db.QueryAsync<string>(ArtifactSweepSql.ReadOldestKeys, parameters, cancellationToken)
                .ConfigureAwait(false);
        }

        return await HoldsOneOfAsync(newest, cancellationToken).ConfigureAwait(false)
            && await HoldsOneOfAsync(oldest, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> HoldsOneOfAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
    {
        foreach (var key in keys)
        {
            var present = await ProbeAsync(key, cancellationToken).ConfigureAwait(false);
            if (present != false)
            {
                return present == true;
            }
        }

        return keys.Count == 0;
    }

    /// <summary>Deletes the page's orphans: unaccounted objects older than the grace period, under this tenant only.</summary>
    public async Task RemoveOrphansAsync(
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
            return;
        }

        var rows = await RowsAsync(orgId, minted.Select(item => item.Id).Distinct().ToList(), cancellationToken)
            .ConfigureAwait(false);
        var cutoff = clock.GetUtcNow() - ArtifactSweeps.OrphanGrace;
        var removed = new List<Guid>();
        try
        {
            foreach (var (listed, id) in minted)
            {
                if (IsAccountedFor(rows.GetValueOrDefault(id), listed.Key) || listed.LastModified > cutoff)
                {
                    continue;
                }

                if (clock.GetUtcNow() >= deadline)
                {
                    break;
                }

                // The page may predate a deletion made since it was listed; only an object still there is a repair.
                if (!dryRun && await ProbeAsync(listed.Key, cancellationToken).ConfigureAwait(false) != true)
                {
                    continue;
                }

                tally.Orphans++;
                if (!dryRun && await deletion.RemoveObjectAsync(listed.Key, cancellationToken).ConfigureAwait(false))
                {
                    removed.Add(id);
                }

                if (removed.Count >= ArtifactSweeps.OrphanAuditBatch)
                {
                    await AuditOrphansAsync(orgId, removed, cancellationToken).ConfigureAwait(false);
                    removed.Clear();
                }
            }
        }
        finally
        {
            // A deleted object is never listed again, so its record is written even when the pass is cancelled or fails.
            using var grace = new CancellationTokenSource(ArtifactSweeps.AuditGrace);
            await AuditOrphansAsync(orgId, removed, grace.Token).ConfigureAwait(false);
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
    /// for with <c>HEAD</c>. A first "absent" is recorded; a later one collects the row for rejection.
    /// </summary>
    public async Task CheckReadyRowsAsync(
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
        var confirmedBefore = clock.GetUtcNow() - ArtifactSweeps.AbsenceConfirmAfter;
        foreach (var row in rows)
        {
            bool? present = listed.Contains(row.ObjectKey) ? true : null;
            if (present is null && clock.GetUtcNow() < deadline)
            {
                present = await ProbeAsync(row.ObjectKey, cancellationToken).ConfigureAwait(false);
            }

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

        if (!dryRun)
        {
            await MarkSightingsAsync(orgId, seen, firstAbsent, cancellationToken).ConfigureAwait(false);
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

    /// <summary>Null when the store could not answer, which is never read as absence.</summary>
    private async Task<bool?> ProbeAsync(string objectKey, CancellationToken cancellationToken)
    {
        try
        {
            return await storage.HeadAsync(objectKey, cancellationToken).ConfigureAwait(false) is not null;
        }
        catch (ObjectStorageException exception)
        {
            LogProbeFailed(exception.Message);
            return null;
        }
    }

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
            new { org_id = orgId, after = range.After, through = range.Through, limit = 2 * ArtifactSweeps.ListPageSize },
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sweep could not check an object: {Failure}")]
    private partial void LogProbeFailed(string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The audit chain was busy (attempt {Attempt}); retrying the sweep's deletion records")]
    private partial void LogAuditBusy(int attempt);
}
