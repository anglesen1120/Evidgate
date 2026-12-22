using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Trackers.Application;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>The claim and status row as <see cref="TrackerSyncRequestSql.Read"/> returns it.</summary>
internal sealed class TrackerSyncStateRow
{
    public string State { get; set; } = "idle";

    public string? Trigger { get; set; }

    public DateTimeOffset NextSyncAt { get; set; }

    public DateTimeOffset? LastFinishedAt { get; set; }

    public DateTimeOffset? LastCompletedAt { get; set; }

    public string? LastOutcome { get; set; }

    public string? LastReason { get; set; }

    public string? LastCounts { get; set; }
}

/// <summary>A connection the sweep found due, read through the sweep role's definer.</summary>
internal sealed record TrackerSyncDue(Guid OrgId, Guid ProjectId, Guid ConnectionId, DateTimeOffset DueAt);

/// <summary>The sync claim and status store over the caller's open tenant scope; the organisation always comes from the scope.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
internal sealed class TrackerSyncRequestStore(ITenantDb db, ITenantScopeAccessor scopes) : ITrackerSyncRequestStore
{
    /// <inheritdoc />
    public async Task<TrackerSyncState?> ReadAsync(Guid projectId, Guid connectionId, CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<TrackerSyncStateRow>(
            TrackerSyncRequestSql.Read,
            new { org_id = scopes.Require().OrgId, project_id = projectId, connection_id = connectionId },
            cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        // The stored trigger is already the wire word (`manual` or `scheduled`); the claim constraint keeps it so.
        return new TrackerSyncState(
            row.State,
            row.Trigger,
            row.NextSyncAt,
            row.LastFinishedAt,
            row.LastCompletedAt,
            row.LastOutcome,
            row.LastReason,
            Counts(row.LastCounts));
    }

    /// <inheritdoc />
    public async Task<bool> ClaimAsync(Guid projectId, Guid connectionId, Guid runId, TrackerSyncTrigger trigger, CancellationToken cancellationToken)
    {
        var claimed = await db.ScalarAsync<Guid?>(
            TrackerSyncRequestSql.Claim,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                connection_id = connectionId,
                run_id = runId,
                run_trigger = trigger == TrackerSyncTrigger.Scheduled ? "scheduled" : "manual",
            },
            cancellationToken).ConfigureAwait(false);
        return claimed is not null;
    }

    // The stored counts only ever hold the seven fixed keys the run writes; a missing key is zero so a caller always
    // reads all seven.
    private static TrackerSyncCountsDto Counts(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return new TrackerSyncCountsDto(0, 0, 0, 0, 0, 0, 0);
        }

        var map = JsonSerializer.Deserialize<Dictionary<string, int>>(json) ?? [];
        int Of(string key) => map.TryGetValue(key, out var value) ? value : 0;
        return new TrackerSyncCountsDto(Of("read"), Of("created"), Of("updated"), Of("unchanged"), Of("items_only"), Of("skipped"), Of("removed"));
    }
}
