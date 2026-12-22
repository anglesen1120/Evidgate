using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Evidgate.Modules.Catalog.Contracts;
using Mediator;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>Links one bug item to exactly one manual or automated test case of the same project.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="TrackerItemId">The bug item to link.</param>
/// <param name="ManualTestCaseId">The manual test case, when this is the target.</param>
/// <param name="TestCaseId">The catalog test case, when this is the target.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record CreateTrackerItemLinkCommand(
    Guid ProjectId,
    Guid TrackerItemId,
    Guid? ManualTestCaseId,
    Guid? TestCaseId,
    string IdempotencyKey) : ICommand<Result<CreateTrackerItemLinkResponse>>, IIdempotentCommand;

/// <summary>
/// Handler of <see cref="CreateTrackerItemLinkCommand"/>: the item must be a live bug and the case live in this
/// project, a pair already linked is 409 <c>already_linked</c> (the unique key arbitrates a race), and nothing is
/// written or audited on a refusal. Only ids travel in the audit row.
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="catalog">The catalog surface, for the catalog case's liveness.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("authoring.tracker_item_link.create")]
[Permission(Permissions.Authoring.Write)]
internal sealed class CreateTrackerItemLinkCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ICatalogContracts catalog,
    IAuditTrail audit) : ICommandHandler<CreateTrackerItemLinkCommand, Result<CreateTrackerItemLinkResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<CreateTrackerItemLinkResponse>> Handle(
        CreateTrackerItemLinkCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(CreateTrackerItemLinkCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<CreateTrackerItemLinkResponse>(scopeError);
        }

        var orgId = scopes.Require().OrgId;

        if (await AuthoringProjectProbe.MissingAsync(db, orgId, command.ProjectId, cancellationToken).ConfigureAwait(false) is { } missingProject)
        {
            return Result.Failure<CreateTrackerItemLinkResponse>(missingProject);
        }

        if ((command.ManualTestCaseId is null) == (command.TestCaseId is null))
        {
            return Result.Failure<CreateTrackerItemLinkResponse>(
                AuthoringErrors.Invalid("/target", "one_target_required", "name exactly one manual test case or catalog test case"));
        }

        var refusal = await BugRefusalAsync(orgId, command, cancellationToken).ConfigureAwait(false)
            ?? await CaseRefusalAsync(orgId, command, cancellationToken).ConfigureAwait(false);
        if (refusal is not null)
        {
            return Result.Failure<CreateTrackerItemLinkResponse>(refusal);
        }

        var actor = await AuthoringRequestScope.ActorMembershipAsync(db, orgId, principals, cancellationToken).ConfigureAwait(false);
        var linkId = Guid.CreateVersion7();
        try
        {
            await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);
            var inserted = await db.QuerySingleOrDefaultAsync<Guid?>(
                TrackerItemLinkSql.Insert,
                new
                {
                    id = linkId,
                    org_id = orgId,
                    project_id = command.ProjectId,
                    tracker_item_id = command.TrackerItemId,
                    manual_test_case_id = command.ManualTestCaseId,
                    test_case_id = command.TestCaseId,
                    linked_by_membership_id = actor,
                },
                cancellationToken).ConfigureAwait(false);
            if (inserted is null)
            {
                return Result.Failure<CreateTrackerItemLinkResponse>(AlreadyLinked());
            }
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Result.Failure<CreateTrackerItemLinkResponse>(AlreadyLinked());
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return Result.Failure<CreateTrackerItemLinkResponse>(AuthoringErrors.Unavailable());
        }

        audit.Describe(new AuditObject("tracker_item_link", linkId.ToString("D"), ProjectId: command.ProjectId));

        return Result.Success(new CreateTrackerItemLinkResponse(linkId), StatusCodes.Status201Created);
    }

    private async Task<Error?> BugRefusalAsync(Guid orgId, CreateTrackerItemLinkCommand command, CancellationToken cancellationToken)
    {
        var item = await db.QuerySingleOrDefaultAsync<TrackerItemForLinkRow>(
            TrackerItemLinkSql.ItemForLink,
            new { org_id = orgId, project_id = command.ProjectId, tracker_item_id = command.TrackerItemId },
            cancellationToken).ConfigureAwait(false);

        if (item is null)
        {
            return AuthoringErrors.Invalid("/tracker_item_id", "bug_not_found", "no live tracker item with that id is visible in this project");
        }

        return string.Equals(item.Kind, "bug", StringComparison.Ordinal)
            ? null
            : AuthoringErrors.Invalid("/tracker_item_id", "not_a_bug", "only a tracker item of kind bug can be linked");
    }

    private async Task<Error?> CaseRefusalAsync(Guid orgId, CreateTrackerItemLinkCommand command, CancellationToken cancellationToken)
    {
        if (command.ManualTestCaseId is { } manualCaseId)
        {
            var live = await db.QuerySingleOrDefaultAsync<bool>(
                TrackerItemLinkSql.ManualCaseLive,
                new { org_id = orgId, project_id = command.ProjectId, case_id = manualCaseId },
                cancellationToken).ConfigureAwait(false);

            return live
                ? null
                : AuthoringErrors.Invalid("/manual_test_case_id", "case_not_found", "no live manual test case with that id is visible in this project");
        }

        var statuses = await catalog.GetCaseStatusesAsync(orgId, command.ProjectId, [command.TestCaseId!.Value], cancellationToken)
            .ConfigureAwait(false);
        return statuses.TryGetValue(command.TestCaseId.Value, out var status)
            && !string.Equals(status, "archived", StringComparison.Ordinal)
                ? null
                : AuthoringErrors.Invalid("/test_case_id", "case_not_found", "no live catalog test case with that id is visible in this project");
    }

    private static Error AlreadyLinked() => Error.Conflict(
        "conflict",
        "the bug item is already linked to that test case",
        [new ErrorDetail("/tracker_item_id", "already_linked")]);
}

/// <summary>Removes one bug link of the project; an unknown link or one of another project is a 404.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="LinkId">The link from the route.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record DeleteTrackerItemLinkCommand(Guid ProjectId, Guid LinkId, string IdempotencyKey)
    : ICommand<Result>, IIdempotentCommand;

/// <summary>Handler of <see cref="DeleteTrackerItemLinkCommand"/>: deletes the link row only and audits its id.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("authoring.tracker_item_link.remove")]
[Permission(Permissions.Authoring.Write)]
internal sealed class DeleteTrackerItemLinkCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit) : ICommandHandler<DeleteTrackerItemLinkCommand, Result>
{
    /// <inheritdoc />
    public async ValueTask<Result> Handle(DeleteTrackerItemLinkCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(DeleteTrackerItemLinkCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure(scopeError);
        }

        var orgId = scopes.Require().OrgId;

        if (await AuthoringProjectProbe.MissingAsync(db, orgId, command.ProjectId, cancellationToken).ConfigureAwait(false) is { } missingProject)
        {
            return Result.Failure(missingProject);
        }

        Guid? removed;
        try
        {
            await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);
            removed = await db.QuerySingleOrDefaultAsync<Guid?>(
                TrackerItemLinkSql.Delete,
                new { org_id = orgId, project_id = command.ProjectId, id = command.LinkId },
                cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return Result.Failure(AuthoringErrors.Unavailable());
        }

        if (removed is null)
        {
            return Result.Failure(AuthoringErrors.NotFound("no such tracker item link in this project"));
        }

        audit.Describe(new AuditObject("tracker_item_link", command.LinkId.ToString("D"), ProjectId: command.ProjectId));

        return Result.Success(StatusCodes.Status204NoContent);
    }
}
