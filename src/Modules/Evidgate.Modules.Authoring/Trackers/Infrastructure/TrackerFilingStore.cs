using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Trackers.Application;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary><see cref="ITrackerFilingStore"/> over the ambient tenant transaction.</summary>
internal sealed class TrackerFilingStore(ITenantDb db, ITenantScopeAccessor scopes) : ITrackerFilingStore
{
    public async Task<TrackerManualSource?> FindManualSourceAsync(Guid projectId, Guid resultId, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<TrackerManualSourceRow>(
            TrackerFilingSql.ManualSource,
            new { org_id = scopes.Require().OrgId, project_id = projectId, result_id = resultId },
            ct).ConfigureAwait(false);
        return row is null
            ? null
            : new TrackerManualSource(
                row.Status, row.Superseded, row.Note, row.ManualRunId, row.ManualTestCaseId, row.Content,
                row.BuildLabel, row.ReleaseId, row.EnvironmentRevisionId);
    }

    public async Task<TrackerStoredTarget> FindTargetAsync(Guid projectId, Guid connectionId, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<TrackerTargetRow>(
            TrackerFilingSql.Target, Of(projectId, connectionId), ct).ConfigureAwait(false);
        var selection = row is { Selection: { } json, SelectionHash: { } hash }
            ? TrackerSelection.FromStored(json, hash)
            : null;
        return new TrackerStoredTarget(selection, row?.UpstreamResourceId);
    }

    public async Task<TrackerWriteState?> LockWriteStateAsync(Guid projectId, Guid connectionId, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<TrackerWriteStateRow>(
            TrackerFilingSql.LockWriteState, Of(projectId, connectionId), ct).ConfigureAwait(false);
        return row is null
            ? null
            : new TrackerWriteState(TrackerWire.ParseState(row.State), row.CreateIssueEnabled);
    }

    public async Task<TrackerIssueOperation?> FindBySourceAsync(
        Guid projectId, Guid connectionId, TrackerIssueSource source, CancellationToken ct) =>
        Map(await db.QuerySingleOrDefaultAsync<TrackerIssueOperationRow>(
            TrackerFilingSql.BySource,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                connection_id = connectionId,
                manual_result_id = source.IsManual ? source.ManualResultId : (Guid?)null,
                run_id = source.IsManual ? (Guid?)null : source.RunId,
                execution_key = source.ExecutionKey,
                attempt_no = source.IsManual ? (int?)null : source.AttemptNo,
            },
            ct).ConfigureAwait(false));

    public async Task<TrackerIssueOperation?> FindAsync(Guid projectId, Guid operationId, CancellationToken ct) =>
        Map(await db.QuerySingleOrDefaultAsync<TrackerIssueOperationRow>(
            TrackerFilingSql.ById, ById(projectId, operationId), ct).ConfigureAwait(false));

    public async Task<TrackerIssueOperation?> LockAsync(Guid projectId, Guid operationId, CancellationToken ct) =>
        Map(await db.QuerySingleOrDefaultAsync<TrackerIssueOperationRow>(
            TrackerFilingSql.Lock, ById(projectId, operationId), ct).ConfigureAwait(false));

    public async Task<bool> TryReserveAsync(TrackerIssueOperation operation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var source = operation.Source;
        var id = await db.ScalarAsync<Guid?>(
            TrackerFilingSql.Reserve,
            new
            {
                id = operation.Id,
                org_id = scopes.Require().OrgId,
                project_id = operation.ProjectId,
                connection_id = operation.ConnectionId,
                provider = TrackerProviders.ToWire(operation.Provider),
                requested_by_membership_id = operation.RequestedByMembershipId,
                manual_result_id = source.IsManual ? source.ManualResultId : (Guid?)null,
                manual_test_case_id = operation.ManualTestCaseId,
                run_id = source.IsManual ? (Guid?)null : source.RunId,
                execution_key = source.ExecutionKey,
                attempt_no = source.IsManual ? (int?)null : source.AttemptNo,
                test_case_id = operation.TestCaseId,
                client_issue_id = operation.ClientIssueId,
                target_resource_id = operation.Target.ResourceId,
                target_project_ref = operation.Target.ProjectKey,
                content_hash = operation.ContentHash,
                evidence_url = operation.EvidenceUrl.AbsoluteUri,
                reserved_at = operation.ReservedAt,
            },
            ct).ConfigureAwait(false);
        return id is not null;
    }

    public async Task<bool> TryMarkDispatchedAsync(Guid projectId, Guid operationId, DateTimeOffset now, CancellationToken ct) =>
        await db.ExecuteAsync(
            TrackerFilingSql.MarkDispatched,
            new { org_id = scopes.Require().OrgId, project_id = projectId, id = operationId, now },
            ct).ConfigureAwait(false) == 1;

    public async Task<bool> SetStateAsync(
        Guid projectId, Guid operationId, string from, string to, string? refusalReason, CancellationToken ct) =>
        await db.ExecuteAsync(
            TrackerFilingSql.SetState,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                id = operationId,
                from,
                to,
                refusal_reason = refusalReason,
            },
            ct).ConfigureAwait(false) == 1;

    public async Task StoreCreatedAsync(TrackerIssueOperation locked, TrackerIssueRef issue, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(locked);
        ArgumentNullException.ThrowIfNull(issue);

        var orgId = scopes.Require().OrgId;
        var item = await db.QuerySingleOrDefaultAsync<TrackerItemUpsertRow>(
            TrackerImportSql.UpsertItem,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                project_id = locked.ProjectId,
                connection_id = locked.ConnectionId,
                provider_id = issue.ProviderId,
                provider_key = issue.Key,
                kind = "bug",
                // The marker lookup answers the provider's text, which may have been edited past the column's bound.
                title = TrackerImportText.Normalize(issue.Title, 200) is { Length: > 0 } title ? title : null,
                url = issue.Url,
                is_open = true,
                content_hash = locked.ContentHash,
                selection_hash = (string?)null,
            },
            ct).ConfigureAwait(false) ?? throw new InvalidOperationException("the tracker item upsert answered no row");

        await LinkCaseAsync(orgId, locked, item.Id, ct).ConfigureAwait(false);
        var stored = await db.ExecuteAsync(
            TrackerFilingSql.SetCreated,
            new
            {
                org_id = orgId,
                project_id = locked.ProjectId,
                id = locked.Id,
                provider_issue_id = issue.ProviderId,
                issue_key = issue.Key,
                tracker_item_id = item.Id,
            },
            ct).ConfigureAwait(false);
        if (stored != 1)
        {
            throw new InvalidOperationException("a locked tracker filing could not be marked created");
        }
    }

    // A case deleted since the failure keeps its filing and simply gets no link.
    private async Task LinkCaseAsync(Guid orgId, TrackerIssueOperation operation, Guid itemId, CancellationToken ct)
    {
        if (operation.ManualTestCaseId is null && operation.TestCaseId is null)
        {
            return;
        }

        if (operation.ManualTestCaseId is { } manualCase
            && await db.ScalarAsync<int?>(
                TrackerFilingSql.LiveManualCase,
                new { org_id = orgId, project_id = operation.ProjectId, id = manualCase },
                ct).ConfigureAwait(false) is null)
        {
            return;
        }

        await db.ExecuteAsync(
            TrackerItemLinkSql.Insert,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                project_id = operation.ProjectId,
                tracker_item_id = itemId,
                manual_test_case_id = operation.ManualTestCaseId,
                test_case_id = operation.ManualTestCaseId is null ? operation.TestCaseId : null,
                linked_by_membership_id = operation.RequestedByMembershipId,
            },
            ct).ConfigureAwait(false);
    }

    private object Of(Guid projectId, Guid connectionId) =>
        new { org_id = scopes.Require().OrgId, project_id = projectId, connection_id = connectionId };

    private object ById(Guid projectId, Guid operationId) =>
        new { org_id = scopes.Require().OrgId, project_id = projectId, id = operationId };

    private static TrackerIssueOperation? Map(TrackerIssueOperationRow? row) =>
        row is null
            ? null
            : new TrackerIssueOperation(
                row.Id,
                row.ProjectId,
                row.ConnectionId,
                TrackerWire.ParseProvider(row.Provider),
                new TrackerIssueSource(
                    row.ManualResultId ?? Guid.Empty, row.RunId ?? Guid.Empty, row.ExecutionKey, row.AttemptNo ?? 0),
                row.ManualTestCaseId,
                row.TestCaseId,
                row.ClientIssueId,
                new TrackerIssueTarget(row.TargetResourceId, row.TargetProjectRef),
                row.RequestedByMembershipId,
                row.ContentHash,
                new Uri(row.EvidenceUrl),
                row.State,
                row.RefusalReason,
                new DateTimeOffset(DateTime.SpecifyKind(row.ReservedAt, DateTimeKind.Utc)),
                row.DispatchedAt is { } dispatched
                    ? new DateTimeOffset(DateTime.SpecifyKind(dispatched, DateTimeKind.Utc))
                    : null,
                row.ProviderIssueId,
                row.IssueKey,
                row.TrackerItemId);
}
