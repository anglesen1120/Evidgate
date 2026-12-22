using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Mediator;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>A keyset page of the project's live bug items (<c>GET .../tracker-bugs</c>).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Query">The case-insensitive substring filter over key and title, or null.</param>
/// <param name="Cursor">The opaque cursor of the previous page, or null for the first.</param>
/// <param name="Limit">The page size the route already bounded.</param>
/// <param name="RequestError">The first edge validation error, answered after authorization.</param>
internal sealed record ListTrackerBugsQuery(
    Guid ProjectId,
    string? Query,
    string? Cursor,
    int Limit,
    Error? RequestError = null) : IQuery<Result<TrackerBugListResponse>>;

/// <summary>Handler of <see cref="ListTrackerBugsQuery"/>: stored bug items only, oldest first, no provider call.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class ListTrackerBugsQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IQueryHandler<ListTrackerBugsQuery, Result<TrackerBugListResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<TrackerBugListResponse>> Handle(ListTrackerBugsQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ListTrackerBugsQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<TrackerBugListResponse>(scopeError);
        }

        if (query.RequestError is { } requestError)
        {
            return Result.Failure<TrackerBugListResponse>(requestError);
        }

        DateTimeOffset? afterCreatedAt = null;
        Guid? afterId = null;
        if (query.Cursor is not null)
        {
            if (!KeysetCursor.TryDecode(query.Cursor, out var createdAt, out var id))
            {
                return Result.Failure<TrackerBugListResponse>(
                    AuthoringErrors.Invalid("/cursor", "invalid", "the cursor is not one this list issued"));
            }

            afterCreatedAt = createdAt;
            afterId = id;
        }

        if (await RequirementGate.RefusalAsync(db, scopes, principals, tenant, query.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure<TrackerBugListResponse>(refusal);
        }

        var rows = await db.QueryAsync<TrackerBugRow>(
            TrackerItemLinkSql.ListBugs,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = query.ProjectId,
                q = query.Query,
                after_created_at = afterCreatedAt,
                after_id = afterId,
                limit = query.Limit + 1,
            },
            cancellationToken).ConfigureAwait(false);

        var page = rows.Take(query.Limit).Select(row => new TrackerBugDto(
            row.Id,
            row.Provider,
            row.ProviderKey,
            row.Title,
            TrackerDisplayUrl.For(row.Provider, row.Url),
            row.IsOpen)).ToList();
        var next = rows.Count > query.Limit
            ? KeysetCursor.Encode(new DateTimeOffset(DateTime.SpecifyKind(rows[query.Limit - 1].CreatedAt, DateTimeKind.Utc)), rows[query.Limit - 1].Id)
            : null;

        return Result.Success(new TrackerBugListResponse(page, next));
    }
}

/// <summary>The open bugs linked to one manual or catalog test case (<c>GET .../tracker-item-links</c>).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ManualTestCaseId">The manual test case, when this is the target.</param>
/// <param name="TestCaseId">The catalog test case, when this is the target.</param>
/// <param name="RequestError">The first edge validation error, answered after authorization.</param>
internal sealed record ListTrackerItemLinksQuery(
    Guid ProjectId,
    Guid? ManualTestCaseId,
    Guid? TestCaseId,
    Error? RequestError = null) : IQuery<Result<TrackerItemLinkListResponse>>;

/// <summary>Handler of <see cref="ListTrackerItemLinksQuery"/>: only open, live bug items, at most 200 links.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class ListTrackerItemLinksQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IQueryHandler<ListTrackerItemLinksQuery, Result<TrackerItemLinkListResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<TrackerItemLinkListResponse>> Handle(ListTrackerItemLinksQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ListTrackerItemLinksQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<TrackerItemLinkListResponse>(scopeError);
        }

        if (query.RequestError is { } requestError)
        {
            return Result.Failure<TrackerItemLinkListResponse>(requestError);
        }

        if ((query.ManualTestCaseId is null) == (query.TestCaseId is null))
        {
            return Result.Failure<TrackerItemLinkListResponse>(
                AuthoringErrors.Invalid("/target", "one_target_required", "name exactly one manual test case or catalog test case"));
        }

        if (await RequirementGate.RefusalAsync(db, scopes, principals, tenant, query.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure<TrackerItemLinkListResponse>(refusal);
        }

        var parameters = new
        {
            org_id = scopes.Require().OrgId,
            project_id = query.ProjectId,
            case_id = query.ManualTestCaseId ?? query.TestCaseId,
            limit = TrackerItemLinkSql.MaxLinks + 1,
        };
        var rows = await db.QueryAsync<TrackerItemLinkRow>(
            query.ManualTestCaseId is not null ? TrackerItemLinkSql.ListManualCaseLinks : TrackerItemLinkSql.ListCatalogCaseLinks,
            parameters,
            cancellationToken).ConfigureAwait(false);

        var page = rows.Take(TrackerItemLinkSql.MaxLinks).Select(row => new TrackerItemLinkDto(
            row.LinkId,
            new TrackerBugDto(
                row.TrackerItemId,
                row.Provider,
                row.ProviderKey,
                row.Title,
                TrackerDisplayUrl.For(row.Provider, row.Url),
                row.IsOpen))).ToList();

        return Result.Success(new TrackerItemLinkListResponse(page, rows.Count > TrackerItemLinkSql.MaxLinks));
    }
}
