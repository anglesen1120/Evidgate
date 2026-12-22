using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// Asks for a sync of one connection (<c>POST …/tracker-connections/{c}/sync</c>). The claim takes one run at a time
/// per connection, so a second request while one is queued or running queues nothing and answers the same status.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ConnectionId">The connection from the route.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record RequestTrackerSyncCommand(Guid ProjectId, Guid ConnectionId, string IdempotencyKey)
    : ICommand<Result<TrackerSyncStatusDto>>, IIdempotentCommand;

/// <summary>Handler of <see cref="RequestTrackerSyncCommand"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam, for the project check.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose token may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="connections">The connection store.</param>
/// <param name="sync">The sync claim and status store.</param>
/// <param name="outbox">The outbox the run task is written to, in this request's transaction.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("tracker.sync.request")]
[Permission(Permissions.Project.Write)]
internal sealed class RequestTrackerSyncCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ITrackerConnectionStore connections,
    ITrackerSyncRequestStore sync,
    IOutboxWriter outbox,
    IAuditTrail audit) : ICommandHandler<RequestTrackerSyncCommand, Result<TrackerSyncStatusDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<TrackerSyncStatusDto>> Handle(RequestTrackerSyncCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(RequestTrackerSyncCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<TrackerSyncStatusDto>(scopeError);
        }

        var orgId = scopes.Require().OrgId;
        if (await AuthoringProjectProbe.MissingAsync(db, orgId, command.ProjectId, cancellationToken).ConfigureAwait(false) is { } missing)
        {
            return Result.Failure<TrackerSyncStatusDto>(missing);
        }

        // RLS hides another tenant's row and the project filter hides another project's: both read as absent.
        var connection = await connections.FindAsync(command.ProjectId, command.ConnectionId, cancellationToken).ConfigureAwait(false);
        if (connection is null)
        {
            return Result.Failure<TrackerSyncStatusDto>(TrackerErrors.ConnectionNotFound);
        }

        if (connection.State != TrackerConnectionState.Active)
        {
            return Result.Failure<TrackerSyncStatusDto>(TrackerErrors.ReauthRequired);
        }

        if (await sync.ReadAsync(command.ProjectId, command.ConnectionId, cancellationToken).ConfigureAwait(false) is null)
        {
            return Result.Failure<TrackerSyncStatusDto>(AuthoringErrors.Invalid(
                "/selection", "selection_required", "import the connection once before syncing it"));
        }

        var queued = await TrackerSyncRequests.ClaimAndEnqueueAsync(
            sync, outbox, orgId, command.ProjectId, command.ConnectionId, TrackerSyncTrigger.Manual, cancellationToken).ConfigureAwait(false);

        audit.Describe(new AuditObject(
            "tracker_connection",
            command.ConnectionId.ToString("D", CultureInfo.InvariantCulture),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal) { ["outcome"] = queued ? "queued" : "already_queued" },
            ProjectId: command.ProjectId));

        var status = await sync.ReadAsync(command.ProjectId, command.ConnectionId, cancellationToken).ConfigureAwait(false);
        return Result.Success(TrackerSyncRequests.ToDto(status), StatusCodes.Status202Accepted);
    }
}
