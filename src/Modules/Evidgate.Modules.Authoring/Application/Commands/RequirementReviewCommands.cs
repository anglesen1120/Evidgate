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
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Mediator;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Authoring.Application.Commands;

/// <summary>Moves one stale link to the requirement's current head version under the same link id.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="RequirementId">The requirement from the route.</param>
/// <param name="LinkId">The link from the route.</param>
/// <param name="PinnedVersionId">The pin the caller read.</param>
/// <param name="ExpectedVersionId">The head the caller read.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record RelinkRequirementCommand(
    Guid ProjectId,
    Guid RequirementId,
    Guid LinkId,
    Guid PinnedVersionId,
    Guid ExpectedVersionId,
    string IdempotencyKey) : ICommand<Result<RequirementLinkResponse>>, IIdempotentCommand;

/// <summary>Handler of <see cref="RelinkRequirementCommand"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="writer">The one code path of the requirement tables.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("authoring.requirement_link.relink")]
[Permission(Permissions.Authoring.Write)]
internal sealed class RelinkRequirementCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    RequirementWriter writer,
    IAuditTrail audit) : ICommandHandler<RelinkRequirementCommand, Result<RequirementLinkResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<RequirementLinkResponse>> Handle(
        RelinkRequirementCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(RelinkRequirementCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<RequirementLinkResponse>(scopeError);
        }

        var orgId = scopes.Require().OrgId;

        if (await AuthoringProjectProbe.MissingAsync(db, orgId, command.ProjectId, cancellationToken).ConfigureAwait(false) is { } missingProject)
        {
            return Result.Failure<RequirementLinkResponse>(missingProject);
        }

        var actor = await AuthoringRequestScope.ActorMembershipAsync(db, orgId, principals, cancellationToken).ConfigureAwait(false);
        var moved = await writer.RelinkLinkAsync(
            orgId,
            new RequirementLinkRelink(
                command.ProjectId,
                command.RequirementId,
                command.LinkId,
                command.PinnedVersionId,
                command.ExpectedVersionId,
                actor),
            cancellationToken).ConfigureAwait(false);

        if (!moved.IsSuccess)
        {
            return Result.Failure<RequirementLinkResponse>(moved.Error!);
        }

        var link = moved.Value;
        audit.Describe(RequirementAudit.Relinked(command.ProjectId, command.PinnedVersionId, link));

        return Result.Success(new RequirementLinkResponse(
            link.LinkId,
            link.RequirementId,
            link.VersionId,
            link.VersionNo,
            link.ChecklistItemId,
            link.ManualTestCaseId,
            link.Changed));
    }
}

/// <summary>Records that one stale link was reviewed against the current head version with a reason.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="RequirementId">The requirement from the route.</param>
/// <param name="LinkId">The link from the route.</param>
/// <param name="PinnedVersionId">The pin the caller read.</param>
/// <param name="ExpectedVersionId">The head the caller read.</param>
/// <param name="Reason">The reason as sent, or null when absent; validated before any read.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record DismissRequirementCommand(
    Guid ProjectId,
    Guid RequirementId,
    Guid LinkId,
    Guid PinnedVersionId,
    Guid ExpectedVersionId,
    string? Reason,
    string IdempotencyKey) : ICommand<Result<RequirementLinkReviewResponse>>, IIdempotentCommand;

/// <summary>Handler of <see cref="DismissRequirementCommand"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="writer">The one code path of the requirement tables.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("authoring.requirement_link.dismiss")]
[Permission(Permissions.Authoring.Write)]
internal sealed class DismissRequirementCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    RequirementWriter writer,
    IAuditTrail audit) : ICommandHandler<DismissRequirementCommand, Result<RequirementLinkReviewResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<RequirementLinkReviewResponse>> Handle(
        DismissRequirementCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(DismissRequirementCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<RequirementLinkReviewResponse>(scopeError);
        }

        // Body fields first: a bad reason writes nothing and reads nothing.
        if (RequirementReviewReason.Check(command.Reason, out var reason) is { } reasonError)
        {
            return Result.Failure<RequirementLinkReviewResponse>(reasonError);
        }

        var orgId = scopes.Require().OrgId;

        if (await AuthoringProjectProbe.MissingAsync(db, orgId, command.ProjectId, cancellationToken).ConfigureAwait(false) is { } missingProject)
        {
            return Result.Failure<RequirementLinkReviewResponse>(missingProject);
        }

        var actor = await AuthoringRequestScope.ActorMembershipAsync(db, orgId, principals, cancellationToken).ConfigureAwait(false);
        var recorded = await writer.DismissLinkAsync(
            orgId,
            new RequirementLinkDismiss(
                command.ProjectId,
                command.RequirementId,
                command.LinkId,
                command.PinnedVersionId,
                command.ExpectedVersionId,
                reason,
                actor),
            cancellationToken).ConfigureAwait(false);

        return recorded.IsSuccess
            ? Answer(command.ProjectId, recorded.Value)
            : Result.Failure<RequirementLinkReviewResponse>(recorded.Error!);
    }

    private Result<RequirementLinkReviewResponse> Answer(Guid projectId, RequirementLinkReviewRow review)
    {
        var response = new RequirementLinkReviewResponse(
            review.LinkId,
            review.RequirementId,
            review.PinnedVersionId,
            review.ReviewedVersionId,
            review.ReviewedVersionNo,
            review.Changed);

        if (!review.Changed)
        {
            audit.Suppress();

            return Result.Success(response);
        }

        audit.Describe(RequirementAudit.Dismissed(projectId, review));

        return Result.Success(response, StatusCodes.Status201Created);
    }
}
