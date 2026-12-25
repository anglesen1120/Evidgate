using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Application.Queries;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Evidgate.Modules.Policy.Contracts;
using Mediator;

namespace Evidgate.Modules.Orchestrator.Application.Releases;

/// <summary>A cursor page of a project's releases, newest first (<c>GET /v1/projects/{p}/releases</c>).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Cursor">Opaque descending cursor issued by this route, or null for the first page.</param>
/// <param name="Limit">Page size, 1–200.</param>
internal sealed record ListReleasesQuery(Guid ProjectId, string? Cursor, int Limit) : IQuery<Result<ReleasePage>>;

/// <summary>
/// Handler of <see cref="ListReleasesQuery"/>: the project check, one keyset statement newest first (one extra row
/// decides the next page), then, only for a caller holding <c>decision:read</c>, one Policy batch read for the page's
/// stored decisions — never a per-row read and never a join across module tables. A release's verdict is
/// <c>decision:read</c> data while the route answers under <c>run:read</c>: without it the three decision members are
/// null and Policy is never asked. The project boundary runs first, so a foreign project keeps its one 404.
/// </summary>
[Permission(Permissions.Run.Read)]
internal sealed class ListReleasesQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IPermissionEvaluator permissions,
    IReleaseDecisionReader decisions)
    : IQueryHandler<ListReleasesQuery, Result<ReleasePage>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ReleasePage>> Handle(ListReleasesQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(ListReleasesQuery));

        if (await RunReadAccess.CheckProjectAsync(query.ProjectId, db, principals, tenant, cancellationToken)
                .ConfigureAwait(false) is { } projectError)
        {
            return Result.Failure<ReleasePage>(projectError);
        }

        var verdictsVisible = await RunReadAccess
            .CanReadDecisionsAsync(principals, tenant, permissions, cancellationToken)
            .ConfigureAwait(false);

        var firstPage = query.Cursor is null;
        DateTimeOffset cursorCreatedAt = default;
        Guid cursorId = default;
        if (!firstPage && !KeysetCursor.TryDecodeDescending(query.Cursor, out cursorCreatedAt, out cursorId))
        {
            return Result.Failure<ReleasePage>(Error.Invalid(
                "the cursor is not a value this endpoint issued",
                [new ErrorDetail("cursor", "malformed")]));
        }

        var orgId = scopes.Require().OrgId;
        var rows = await db.QueryAsync<ReleaseListRow>(
            firstPage ? ReleaseSql.ReleasesFirstPage : ReleaseSql.ReleasesNextPage,
            ReleaseSql.ReleasesPageParameters(
                orgId, query.ProjectId, firstPage ? null : cursorCreatedAt, cursorId, query.Limit + 1),
            cancellationToken).ConfigureAwait(false);

        var hasMore = rows.Count > query.Limit;
        IReadOnlyList<ReleaseListRow> page = hasMore ? [.. rows.Take(query.Limit)] : rows;
        var latest = await LatestDecisionsAsync(page, verdictsVisible, cancellationToken).ConfigureAwait(false);

        var items = page
            .Select(row => ToSummary(row, verdictsVisible, latest))
            .ToList();

        return Result.Success(new ReleasePage(
            items,
            hasMore ? KeysetCursor.EncodeDescending(page[^1].CreatedAt, page[^1].ReleaseId) : null));
    }

    /// <summary>The stored summary per release, from one Policy batch read; empty without <c>decision:read</c> or rows.</summary>
    private async ValueTask<IReadOnlyDictionary<Guid, ReleaseDecisionSummary>> LatestDecisionsAsync(
        IReadOnlyList<ReleaseListRow> page,
        bool verdictsVisible,
        CancellationToken cancellationToken)
    {
        if (!verdictsVisible || page.Count == 0)
        {
            return new Dictionary<Guid, ReleaseDecisionSummary>();
        }

        var summaries = await decisions
            .FindLatestSummariesAsync([.. page.Select(row => row.ReleaseId)], cancellationToken)
            .ConfigureAwait(false);

        return summaries.ToDictionary(summary => summary.ReleaseId);
    }

    private static ReleaseSummary ToSummary(
        ReleaseListRow row,
        bool verdictsVisible,
        IReadOnlyDictionary<Guid, ReleaseDecisionSummary> latest)
    {
        if (!verdictsVisible)
        {
            return new ReleaseSummary(row.ReleaseId, row.Name, row.State, row.CreatedAt, row.ComponentCount, null, null, null);
        }

        return latest.TryGetValue(row.ReleaseId, out var summary)
            ? new ReleaseSummary(
                row.ReleaseId, row.Name, row.State, row.CreatedAt, row.ComponentCount,
                ReleaseDecisionStatus.Aggregated, summary.DecisionValue, summary.Completeness)
            : new ReleaseSummary(
                row.ReleaseId, row.Name, row.State, row.CreatedAt, row.ComponentCount,
                ReleaseDecisionStatus.Pending, null, null);
    }

    /// <summary>One row as the page statement returns it.</summary>
    private sealed class ReleaseListRow
    {
        public Guid ReleaseId { get; set; }

        public string Name { get; set; } = string.Empty;

        public string State { get; set; } = string.Empty;

        public DateTimeOffset CreatedAt { get; set; }

        public int ComponentCount { get; set; }
    }
}
