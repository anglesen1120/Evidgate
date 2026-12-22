using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>The sync state of one connection (<c>GET …/tracker-connections/{c}/sync</c>): no selection, no token.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ConnectionId">The connection from the route.</param>
internal sealed record GetTrackerSyncStatusQuery(Guid ProjectId, Guid ConnectionId)
    : IQuery<Result<TrackerSyncStatusDto>>;

/// <summary>Handler of <see cref="GetTrackerSyncStatusQuery"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam, for the project check.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose token may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="connections">The connection store.</param>
/// <param name="sync">The sync status store.</param>
[Permission(Permissions.Project.Read)]
internal sealed class GetTrackerSyncStatusQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ITrackerConnectionStore connections,
    ITrackerSyncRequestStore sync) : IQueryHandler<GetTrackerSyncStatusQuery, Result<TrackerSyncStatusDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<TrackerSyncStatusDto>> Handle(GetTrackerSyncStatusQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(GetTrackerSyncStatusQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<TrackerSyncStatusDto>(scopeError);
        }

        if (await AuthoringProjectProbe.MissingAsync(db, scopes.Require().OrgId, query.ProjectId, cancellationToken).ConfigureAwait(false) is { } missing)
        {
            return Result.Failure<TrackerSyncStatusDto>(missing);
        }

        // A disconnected connection is 404 like another project's; a never-synced one read while active is idle.
        if (await connections.FindAsync(query.ProjectId, query.ConnectionId, cancellationToken).ConfigureAwait(false) is null)
        {
            return Result.Failure<TrackerSyncStatusDto>(TrackerErrors.ConnectionNotFound);
        }

        var state = await sync.ReadAsync(query.ProjectId, query.ConnectionId, cancellationToken).ConfigureAwait(false);
        return Result.Success(TrackerSyncRequests.ToDto(state));
    }
}
