using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Mediator;
using Npgsql;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// Writes one page of already-read issues in one short tenant transaction. The provider is never called here: the page was
/// read outside any transaction, so a slow or hung tracker cannot hold a database connection.
/// </summary>
/// <param name="ProjectId">The project from the route; the only project requirements are written in.</param>
/// <param name="ConnectionId">The connection from the route.</param>
/// <param name="Provider">The connection's provider.</param>
/// <param name="ResourceId">The site or team the page was read from; a Jira connection is bound to the first one it imports.</param>
/// <param name="Issues">The page's issues.</param>
/// <param name="Retry">Children of earlier pages that still wait for a parent.</param>
/// <param name="MaxLinks">The most parent links this unit writes; the rest stay pending for a further unit.</param>
internal sealed record ApplyTrackerImportPageCommand(
    Guid ProjectId,
    Guid ConnectionId,
    TrackerProvider Provider,
    string ResourceId,
    IReadOnlyList<ImportedIssue> Issues,
    IReadOnlyList<PendingParent> Retry,
    int MaxLinks) : ICommand<Result<PageOutcome>>
{
    /// <summary>The type name only: the page carries the tracker's text.</summary>
    public override string ToString() => nameof(ApplyTrackerImportPageCommand);
}

/// <summary>Handler of <see cref="ApplyTrackerImportPageCommand"/>.</summary>
/// <param name="db">The tenant-scoped database, for the acting member.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose token may be narrowed to one project.</param>
/// <param name="tenant">The request's tenant context.</param>
/// <param name="store">The connection store, for the ownership check; it reads no credential.</param>
/// <param name="writer">The page writer.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("tracker.import.page")]
[Permission(Permissions.Project.Write)]
internal sealed class ApplyTrackerImportPageCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ITrackerConnectionStore store,
    TrackerImportPageWriter writer,
    IAuditTrail audit) : ICommandHandler<ApplyTrackerImportPageCommand, Result<PageOutcome>>
{
    /// <inheritdoc />
    public async ValueTask<Result<PageOutcome>> Handle(ApplyTrackerImportPageCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ApplyTrackerImportPageCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<PageOutcome>(scopeError);
        }

        if (await store.FindAsync(command.ProjectId, command.ConnectionId, cancellationToken).ConfigureAwait(false) is null)
        {
            return Result.Failure<PageOutcome>(TrackerErrors.ConnectionNotFound);
        }

        var orgId = scopes.Require().OrgId;
        try
        {
            await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);
            var refused = await BindResourceAsync(command, orgId, cancellationToken).ConfigureAwait(false);
            if (refused is not null)
            {
                return Result.Failure<PageOutcome>(refused);
            }

            var membership = await AuthoringRequestScope.ActorMembershipAsync(db, orgId, principals, cancellationToken).ConfigureAwait(false);
            var applied = await writer
                .ApplyAsync(new ImportScope(orgId, command.ProjectId, command.ConnectionId, membership), command.Issues, command.Retry, command.MaxLinks, cancellationToken)
                .ConfigureAwait(false);
            if (!applied.IsSuccess)
            {
                return applied;
            }

            // Counts and identities only: the text of an issue belongs to the tracker and to the requirement versions, not to the audit log.
            var tally = applied.Value.Tally;
            audit.Describe(new AuditObject(
                "tracker_connection",
                command.ConnectionId.ToString("D", CultureInfo.InvariantCulture),
                Metadata: new Dictionary<string, string>
                {
                    ["provider"] = TrackerWire.Code(command.Provider),
                    ["resource_id"] = command.ResourceId,
                    ["issues"] = command.Issues.Count.ToString(CultureInfo.InvariantCulture),
                    ["requirements_created"] = tally.Created.ToString(CultureInfo.InvariantCulture),
                    ["requirements_updated"] = tally.Updated.ToString(CultureInfo.InvariantCulture),
                },
                ProjectId: command.ProjectId));

            return applied;
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return Result.Failure<PageOutcome>(AuthoringErrors.Unavailable());
        }
    }

    // A Jira connection reads one site: the first import binds it to that cloud id and any other site is refused as
    // not offered. A Linear connection is not bound because its resource is a team the token may switch between.
    private async ValueTask<Error?> BindResourceAsync(ApplyTrackerImportPageCommand command, Guid orgId, CancellationToken cancellationToken)
    {
        if (command.Provider != TrackerProvider.JiraCloud)
        {
            return null;
        }

        var parameters = new { org_id = orgId, project_id = command.ProjectId, id = command.ConnectionId, resource_id = command.ResourceId };
        var bound = await db.ScalarAsync<string?>(
            TrackerConnectionSql.BindUpstreamResource, parameters, cancellationToken).ConfigureAwait(false)
            ?? await db.ScalarAsync<string?>(
                TrackerConnectionSql.UpstreamResource, parameters, cancellationToken).ConfigureAwait(false);

        return bound is not null && bound != command.ResourceId ? TrackerImportService.ResourceNotOffered() : null;
    }
}
