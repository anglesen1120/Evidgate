using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Npgsql;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// One write unit of an import: locks the connection row, refuses an inactive connection, binds the Jira site, writes
/// through the page writer with the selection hash and records an audit entry per changed requirement. It runs inside
/// the caller's open tenant scope and audit unit; it never saves the selection and never calls a provider.
/// </summary>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="db">The tenant-scoped database.</param>
/// <param name="writer">The page writer.</param>
/// <param name="audit">The audit trail.</param>
internal sealed class TrackerImportPageUnit(
    ITenantScopeAccessor scopes,
    ITenantDb db,
    TrackerImportPageWriter writer,
    IAuditTrail audit)
{
    /// <summary>Locks the connection row for no key update; null when the project has no such connection.</summary>
    /// <param name="projectId">The project from the route.</param>
    /// <param name="connectionId">The connection from the route.</param>
    /// <param name="ct">Cancellation.</param>
    internal async ValueTask<TrackerConnectionState?> LockConnectionAsync(Guid projectId, Guid connectionId, CancellationToken ct)
    {
        var state = await db.ScalarAsync<string?>(
            TrackerImportSql.LockConnection,
            new { org_id = scopes.Require().OrgId, project_id = projectId, id = connectionId },
            ct).ConfigureAwait(false);
        return state is null ? null : TrackerWire.ParseState(state);
    }

    /// <summary>Applies one write unit of an import.</summary>
    /// <param name="target">Who and what the unit is for.</param>
    /// <param name="issues">The page's issues; empty on a unit that only flushes held-back parent links.</param>
    /// <param name="pending">Children still waiting for a parent.</param>
    /// <param name="maxLinks">The most parent links this unit writes.</param>
    /// <param name="ct">Cancellation.</param>
    internal async ValueTask<Result<PageOutcome>> ApplyAsync(
        TrackerPageTarget target,
        IReadOnlyList<ImportedIssue> issues,
        IReadOnlyList<PendingParent> pending,
        int maxLinks,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(issues);
        ArgumentNullException.ThrowIfNull(pending);

        try
        {
            await AuthoringLockGuard.SetLockTimeoutAsync(db, ct).ConfigureAwait(false);
            if (await LockConnectionAsync(target.ProjectId, target.ConnectionId, ct).ConfigureAwait(false) is not { } state)
            {
                return Result.Failure<PageOutcome>(TrackerErrors.ConnectionNotFound);
            }

            if (state != TrackerConnectionState.Active)
            {
                return Result.Failure<PageOutcome>(state == TrackerConnectionState.NeedsReauth
                    ? TrackerErrors.ReauthRequired
                    : TrackerErrors.ConnectionNotFound);
            }

            if (await BindResourceAsync(target, ct).ConfigureAwait(false) is { } refused)
            {
                return Result.Failure<PageOutcome>(refused);
            }

            var scope = new ImportScope(
                target.OrgId, target.ProjectId, target.ConnectionId, target.MembershipId, target.Selection.Hash);
            var applied = await writer.ApplyAsync(scope, issues, pending, maxLinks, ct).ConfigureAwait(false);
            if (!applied.IsSuccess)
            {
                return applied;
            }

            RecordChanged(target, applied.Value.Tally);
            return applied;
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return Result.Failure<PageOutcome>(AuthoringErrors.Unavailable());
        }
    }

    // A Jira connection reads one site: the first import binds it to that cloud id and any other site is refused as
    // not offered. A Linear connection is not bound because its resource is a team the token may switch between.
    private async ValueTask<Error?> BindResourceAsync(TrackerPageTarget target, CancellationToken ct)
    {
        if (target.Provider != TrackerProvider.JiraCloud)
        {
            return null;
        }

        var resourceId = target.Selection.Filter.ResourceId;
        var parameters = new { org_id = target.OrgId, project_id = target.ProjectId, id = target.ConnectionId, resource_id = resourceId };
        var bound = await db.ScalarAsync<string?>(
            TrackerConnectionSql.BindUpstreamResource, parameters, ct).ConfigureAwait(false)
            ?? await db.ScalarAsync<string?>(
                TrackerConnectionSql.UpstreamResource, parameters, ct).ConfigureAwait(false);

        return bound is not null && bound != resourceId ? TrackerImportService.ResourceNotOffered() : null;
    }

    // Counts and identities only: the text of an issue belongs to the tracker and to the requirement versions, not to the audit log.
    private void RecordChanged(TrackerPageTarget target, ImportTally tally)
    {
        var written = new List<(Guid Id, string Outcome)>();
        var seen = new HashSet<Guid>();
        foreach (var id in tally.CreatedIds)
        {
            if (seen.Add(id))
            {
                written.Add((id, "created"));
            }
        }

        foreach (var id in tally.UpdatedIds)
        {
            if (seen.Add(id))
            {
                written.Add((id, "updated"));
            }
        }

        foreach (var (id, outcome) in written)
        {
            audit.Describe(new AuditObject(
                "requirement",
                id.ToString("D", CultureInfo.InvariantCulture),
                Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["provider"] = TrackerWire.Code(target.Provider),
                    ["resource_id"] = target.Selection.Filter.ResourceId,
                    ["outcome"] = outcome,
                },
                ProjectId: target.ProjectId));
            audit.Record("tracker.requirement.write", target.Actor);
        }
    }
}
