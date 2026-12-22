using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Evidence.Application.Deletion;

internal sealed record PendingDeletionRow(Guid Id, string ObjectKey);

internal sealed record MovedArtifactRow(Guid Id, Guid ProjectId);

/// <summary>What one pass over pending deletions did.</summary>
/// <param name="Deleted">Rows this pass moved to <c>deleted</c>.</param>
/// <param name="Cursor">Where a later task resumes, or null when the pass reached the end.</param>
internal sealed record PendingDeletionPass(int Deleted, Guid? Cursor);

/// <summary>
/// The one path from <c>pending_delete</c> to <c>deleted</c>, shared by both jobs: delete the object with no
/// transaction open, require a <c>HEAD</c> to find nothing, then move the row and audit it in one transaction. A
/// failure at any step leaves the row pending, and deleting an absent object succeeds, so a retry converges.
/// </summary>
internal sealed partial class ArtifactDeletion(
    ITenantScopeFactory scopes,
    ITenantDb db,
    IAuditTrail audit,
    IObjectStorage storage,
    TimeProvider clock,
    ILogger<ArtifactDeletion> logger)
{
    /// <summary>
    /// Deletes one key and answers true only when the store then says it holds nothing there. A failed call is not
    /// absence: it answers false.
    /// </summary>
    public async Task<bool> RemoveObjectAsync(string objectKey, CancellationToken cancellationToken)
    {
        try
        {
            await storage.DeleteAsync(objectKey, cancellationToken).ConfigureAwait(false);
            if (await storage.HeadAsync(objectKey, cancellationToken).ConfigureAwait(false) is null)
            {
                return true;
            }

            LogStillPresent();
        }
        catch (ObjectStorageException exception)
        {
            // The exception carries the operation and the store's error code, never the key or the URL.
            LogStorageFailure(exception.Message);
        }

        EvidgateTelemetry.RecordRetentionFailure("delete");
        return false;
    }

    /// <summary>Finishes pending deletions of one tenant in id order, from <paramref name="after"/>.</summary>
    /// <param name="orgId">The tenant.</param>
    /// <param name="after">The last id an earlier task reached, or <see cref="Guid.Empty"/>.</param>
    /// <param name="markedBefore">Only rows marked at or before this instant; null takes every pending row.</param>
    /// <param name="deadline">When to stop and hand over a cursor.</param>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <exception cref="InvalidOperationException">The store refused too many deletions in a row.</exception>
    public async Task<PendingDeletionPass> FinishPendingAsync(
        Guid orgId,
        Guid after,
        DateTimeOffset? markedBefore,
        DateTimeOffset deadline,
        CancellationToken cancellationToken)
    {
        var deleted = 0;
        var streak = 0;
        var unreachable = false;
        while (true)
        {
            var rows = await ReadAsync(orgId, after, markedBefore, cancellationToken).ConfigureAwait(false);
            var verified = new List<Guid>(rows.Count);
            var stopped = false;
            foreach (var row in rows)
            {
                if (clock.GetUtcNow() >= deadline)
                {
                    stopped = true;
                    break;
                }

                after = row.Id;
                if (await RemoveObjectAsync(row.ObjectKey, cancellationToken).ConfigureAwait(false))
                {
                    verified.Add(row.Id);
                    streak = 0;
                }
                else if (++streak >= ArtifactSweeps.ConsecutiveFailureLimit)
                {
                    // Rows that always fail must not hide the ones behind them; only a silent store stops the pass.
                    if (!await StoreAnswersAsync(row.ObjectKey, cancellationToken).ConfigureAwait(false))
                    {
                        unreachable = true;
                        break;
                    }

                    streak = 0;
                }
            }

            deleted += await CommitDeletedAsync(orgId, verified, cancellationToken).ConfigureAwait(false);
            if (unreachable)
            {
                throw new InvalidOperationException("object storage failed too many deletions in a row and does not answer");
            }

            if (stopped)
            {
                return new PendingDeletionPass(deleted, after);
            }

            if (rows.Count < ArtifactSweeps.RowBatch)
            {
                return new PendingDeletionPass(deleted, null);
            }
        }
    }

    private async Task<bool> StoreAnswersAsync(string objectKey, CancellationToken cancellationToken)
    {
        try
        {
            await storage.HeadAsync(objectKey, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (ObjectStorageException exception)
        {
            LogStorageFailure(exception.Message);
            return false;
        }
    }

    private async Task<IReadOnlyList<PendingDeletionRow>> ReadAsync(
        Guid orgId,
        Guid after,
        DateTimeOffset? markedBefore,
        CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);
        return await db.QueryAsync<PendingDeletionRow>(
            ArtifactSweepSql.ReadPendingDelete,
            new { org_id = orgId, after, marked_before = markedBefore, limit = ArtifactSweeps.RowBatch },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> CommitDeletedAsync(Guid orgId, List<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return 0;
        }

        await using var scope = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        var moved = await db.QueryAsync<MovedArtifactRow>(
            ArtifactSweepSql.MarkDeleted,
            new { org_id = orgId, ids },
            cancellationToken).ConfigureAwait(false);
        if (moved.Count == 0)
        {
            return 0;
        }

        using var unit = audit.BeginUnit();
        foreach (var row in moved)
        {
            audit.Describe(new AuditObject("artifact", row.Id.ToString("D"), ProjectId: row.ProjectId));
            audit.Record(ArtifactSweeps.ObjectDeletedAction, ArtifactSweeps.SystemActor);
        }

        await audit.FlushAsync(orgId, db, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        EvidgateTelemetry.RecordRetentionDeleted(moved.Count);
        return moved.Count;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Artifact deletion failed: {Failure}")]
    private partial void LogStorageFailure(string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An object is still present after its delete; the row stays pending")]
    private partial void LogStillPresent();
}
