using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Mediator;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// The connection an import reads through, proved to belong to the caller's project, with its decrypted access token.
/// The token lives only in this value for the length of one request and is never printed.
/// </summary>
/// <param name="ConnectionId">The connection from the route.</param>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Provider">The connection's provider.</param>
/// <param name="AccessToken">The decrypted access token.</param>
internal sealed record TrackerImportSession(Guid ConnectionId, Guid ProjectId, TrackerProvider Provider, string AccessToken)
{
    /// <summary>The type name only: the session holds a credential.</summary>
    public override string ToString() => nameof(TrackerImportSession);
}

/// <summary>Unit one of a resource list or a preview: permission, project, ownership and token, before any provider call.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ConnectionId">The connection from the route.</param>
internal sealed record BeginTrackerReadQuery(Guid ProjectId, Guid ConnectionId) : IQuery<Result<TrackerImportSession>>
{
    /// <summary>The type name only.</summary>
    public override string ToString() => nameof(BeginTrackerReadQuery);
}

/// <summary>Unit one of an import: the same checks as a read, behind the write permission, with an audit entry.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ConnectionId">The connection from the route.</param>
internal sealed record BeginTrackerImportCommand(Guid ProjectId, Guid ConnectionId) : ICommand<Result<TrackerImportSession>>
{
    /// <summary>The type name only.</summary>
    public override string ToString() => nameof(BeginTrackerImportCommand);
}

/// <summary>The order every import unit checks in: the caller's project scope, the connection's ownership, then the token.</summary>
internal static class TrackerImportAccess
{
    /// <summary>
    /// A foreign, disconnected or other-tenant connection answers 404 before the credential column is read. A connection
    /// that needs reauthorisation, holds an expired token or an unusable cipher answers 409 without a token.
    /// </summary>
    /// <param name="projectId">The project from the route.</param>
    /// <param name="connectionId">The connection from the route.</param>
    /// <param name="principals">The caller.</param>
    /// <param name="tenant">The request's tenant context.</param>
    /// <param name="store">The connection store.</param>
    /// <param name="time">The clock for the expiry check.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal static async ValueTask<Result<TrackerImportSession>> OpenAsync(
        Guid projectId,
        Guid connectionId,
        IRequestPrincipalAccessor principals,
        IRequestTenantContextAccessor tenant,
        ITrackerConnectionStore store,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (AuthoringRules.Project(projectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<TrackerImportSession>(scopeError);
        }

        if (await store.FindAsync(projectId, connectionId, cancellationToken).ConfigureAwait(false) is null)
        {
            return Result.Failure<TrackerImportSession>(TrackerErrors.ConnectionNotFound);
        }

        var grant = await store.ReadAccessAsync(projectId, connectionId, cancellationToken).ConfigureAwait(false);
        if (grant is null)
        {
            return Result.Failure<TrackerImportSession>(TrackerErrors.ConnectionNotFound);
        }

        var expired = grant.ExpiresAt is { } expiresAt && expiresAt <= time.GetUtcNow();
        if (grant.State != TrackerConnectionState.Active || grant.AccessToken is null || expired)
        {
            return Result.Failure<TrackerImportSession>(TrackerErrors.ReauthRequired);
        }

        return Result.Success(new TrackerImportSession(connectionId, projectId, grant.Provider, grant.AccessToken));
    }
}

/// <summary>Handler of <see cref="BeginTrackerReadQuery"/>.</summary>
/// <param name="principals">The caller, whose token may be narrowed to one project.</param>
/// <param name="tenant">The request's tenant context.</param>
/// <param name="store">The connection store.</param>
/// <param name="time">The clock.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class BeginTrackerReadQueryHandler(
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ITrackerConnectionStore store,
    TimeProvider time) : IQueryHandler<BeginTrackerReadQuery, Result<TrackerImportSession>>
{
    /// <inheritdoc />
    public async ValueTask<Result<TrackerImportSession>> Handle(BeginTrackerReadQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(BeginTrackerReadQuery));

        ArgumentNullException.ThrowIfNull(query);

        return await TrackerImportAccess
            .OpenAsync(query.ProjectId, query.ConnectionId, principals, tenant, store, time, cancellationToken)
            .ConfigureAwait(false);
    }
}

/// <summary>Handler of <see cref="BeginTrackerImportCommand"/>.</summary>
/// <param name="principals">The caller, whose token may be narrowed to one project.</param>
/// <param name="tenant">The request's tenant context.</param>
/// <param name="store">The connection store.</param>
/// <param name="time">The clock.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("tracker.import.begin")]
[Permission(Permissions.Authoring.Write)]
internal sealed class BeginTrackerImportCommandHandler(
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ITrackerConnectionStore store,
    TimeProvider time,
    IAuditTrail audit) : ICommandHandler<BeginTrackerImportCommand, Result<TrackerImportSession>>
{
    /// <inheritdoc />
    public async ValueTask<Result<TrackerImportSession>> Handle(BeginTrackerImportCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(BeginTrackerImportCommand));

        ArgumentNullException.ThrowIfNull(command);

        var session = await TrackerImportAccess
            .OpenAsync(command.ProjectId, command.ConnectionId, principals, tenant, store, time, cancellationToken)
            .ConfigureAwait(false);
        if (!session.IsSuccess)
        {
            return session;
        }

        audit.Describe(new AuditObject(
            "tracker_connection",
            command.ConnectionId.ToString("D", CultureInfo.InvariantCulture),
            Metadata: new Dictionary<string, string> { ["outcome"] = "started" },
            ProjectId: command.ProjectId));

        return session;
    }
}
