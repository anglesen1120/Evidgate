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
using Mediator;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// Writes one page of already-read issues in one short tenant transaction. The provider is never called here: the page was
/// read outside any transaction, so a slow or hung tracker cannot hold a database connection.
/// </summary>
/// <param name="ProjectId">The project from the route; the only project requirements are written in.</param>
/// <param name="ConnectionId">The connection from the route.</param>
/// <param name="Issues">The page's issues.</param>
/// <param name="Retry">Children of earlier pages that still wait for a parent.</param>
internal sealed record ApplyTrackerImportPageCommand(
    Guid ProjectId,
    Guid ConnectionId,
    IReadOnlyList<ImportedIssue> Issues,
    IReadOnlyList<PendingParent> Retry) : ICommand<Result<PageOutcome>>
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
[Permission(Permissions.Authoring.Write)]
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
        var membership = await AuthoringRequestScope.ActorMembershipAsync(db, orgId, principals, cancellationToken).ConfigureAwait(false);
        var applied = await writer
            .ApplyAsync(new ImportScope(orgId, command.ProjectId, command.ConnectionId, membership), command.Issues, command.Retry, cancellationToken)
            .ConfigureAwait(false);
        if (!applied.IsSuccess)
        {
            return applied;
        }

        // Counts only: the text of an issue belongs to the tracker and to the requirement versions, not to the audit log.
        var tally = applied.Value.Tally;
        audit.Describe(new AuditObject(
            "tracker_connection",
            command.ConnectionId.ToString("D", CultureInfo.InvariantCulture),
            Metadata: new Dictionary<string, string>
            {
                ["issues"] = command.Issues.Count.ToString(CultureInfo.InvariantCulture),
                ["requirements_created"] = tally.Created.ToString(CultureInfo.InvariantCulture),
                ["requirements_updated"] = tally.Updated.ToString(CultureInfo.InvariantCulture),
            },
            ProjectId: command.ProjectId));

        return applied;
    }
}
