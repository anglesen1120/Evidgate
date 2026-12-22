using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Npgsql;

namespace Evidgate.Modules.Authoring.Application;

/// <summary>A request to move one stale link to the requirement's current head version.</summary>
/// <param name="ProjectId">The project the link must belong to.</param>
/// <param name="RequirementId">The requirement.</param>
/// <param name="LinkId">The link to relink.</param>
/// <param name="PinnedVersionId">The version the caller believes the link pins.</param>
/// <param name="ExpectedVersionId">The head version the caller read.</param>
/// <param name="LinkedByMembershipId">Who moved the pin, or null for a service principal.</param>
internal sealed record RequirementLinkRelink(
    Guid ProjectId,
    Guid RequirementId,
    Guid LinkId,
    Guid PinnedVersionId,
    Guid ExpectedVersionId,
    Guid? LinkedByMembershipId);

/// <summary>A request to record that one stale link was reviewed against the current head.</summary>
/// <param name="ProjectId">The project the link must belong to.</param>
/// <param name="RequirementId">The requirement.</param>
/// <param name="LinkId">The link to dismiss.</param>
/// <param name="PinnedVersionId">The version the caller believes the link pins.</param>
/// <param name="ExpectedVersionId">The head version the caller read.</param>
/// <param name="Reason">The normalised, validated reason.</param>
/// <param name="ReviewedByMembershipId">The reviewer, or null for a service principal.</param>
internal sealed record RequirementLinkDismiss(
    Guid ProjectId,
    Guid RequirementId,
    Guid LinkId,
    Guid PinnedVersionId,
    Guid ExpectedVersionId,
    string Reason,
    Guid? ReviewedByMembershipId);

/// <summary>The review a dismiss recorded or found.</summary>
/// <param name="LinkId">The reviewed link.</param>
/// <param name="RequirementId">The requirement.</param>
/// <param name="PinnedVersionId">The version the link pins.</param>
/// <param name="ReviewedVersionId">The head version the review vouches for.</param>
/// <param name="ReviewedVersionNo">Its number.</param>
/// <param name="ChecklistItemId">The link's item target, when it is an item.</param>
/// <param name="ManualTestCaseId">The link's case target, when it is a case.</param>
/// <param name="Changed">False when the same review with the same reason already existed.</param>
internal sealed record RequirementLinkReviewRow(
    Guid LinkId,
    Guid RequirementId,
    Guid PinnedVersionId,
    Guid ReviewedVersionId,
    int ReviewedVersionNo,
    Guid? ChecklistItemId,
    Guid? ManualTestCaseId,
    bool Changed);

internal sealed partial class RequirementWriter
{
    /// <summary>
    /// Moves one stale link to the head: delete the old link and insert it again under the same link id, in the
    /// caller's transaction, under the requirement's row lock. A replay therefore answers 412, not 404.
    /// </summary>
    /// <param name="orgId">The tenant; must equal the open scope's organization.</param>
    /// <param name="relink">The request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async ValueTask<Result<RequirementLinkRow>> RelinkLinkAsync(
        Guid orgId,
        RequirementLinkRelink relink,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(relink);
        EnsureScope(orgId);

        try
        {
            await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);

            var head = await LockLiveHeadAsync(orgId, relink.ProjectId, relink.RequirementId, RequirementLinkSql.LockRequirementForReview, cancellationToken).ConfigureAwait(false);
            if (head is null)
            {
                return Failure<RequirementLinkRow>(AuthoringErrors.NotFound("no live requirement with that id is visible in this project"));
            }

            if (relink.ExpectedVersionId != head.HeadVersionId)
            {
                return Failure<RequirementLinkRow>(AuthoringRequestScope.StalePin(head.HeadVersionId));
            }

            var link = await ReadLinkAsync(orgId, relink.ProjectId, relink.RequirementId, relink.LinkId, cancellationToken).ConfigureAwait(false);
            if (link is null)
            {
                return Failure<RequirementLinkRow>(AuthoringErrors.NotFound("no such link on this requirement in this project"));
            }

            var refusal = CheckPinned(relink.PinnedVersionId, link, head.HeadVersionId);
            if (refusal is not null)
            {
                return Failure<RequirementLinkRow>(refusal);
            }

            var create = new RequirementLinkCreate(relink.ProjectId, relink.RequirementId, link.ChecklistItemId, link.ManualTestCaseId, relink.ExpectedVersionId, relink.LinkedByMembershipId);
            if (await TargetRefusalAsync(orgId, create, cancellationToken).ConfigureAwait(false) is { } targetRefusal)
            {
                return Failure<RequirementLinkRow>(targetRefusal);
            }

            var removed = await db.QuerySingleOrDefaultAsync<RequirementLinkRemoved>(
                RequirementLinkSql.DeleteLink,
                new { org_id = orgId, project_id = relink.ProjectId, requirement_id = relink.RequirementId, id = relink.LinkId },
                cancellationToken).ConfigureAwait(false);
            if (removed is null)
            {
                return Failure<RequirementLinkRow>(AuthoringErrors.NotFound("no such link on this requirement in this project"));
            }

            return await InsertLinkAsync(orgId, create, head, link.LinkId, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return Failure<RequirementLinkRow>(AuthoringErrors.Unavailable());
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return Failure<RequirementLinkRow>(AuthoringErrors.Invalid("/target", "not_found", "the target is not in this project"));
        }
    }

    /// <summary>
    /// Records that one stale link was reviewed against the head. The same reason again is a no-op; another reason
    /// for the same link, pin and head is a 409.
    /// </summary>
    /// <param name="orgId">The tenant; must equal the open scope's organization.</param>
    /// <param name="dismiss">The request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async ValueTask<Result<RequirementLinkReviewRow>> DismissLinkAsync(
        Guid orgId,
        RequirementLinkDismiss dismiss,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dismiss);
        EnsureScope(orgId);

        try
        {
            await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);

            var head = await LockLiveHeadAsync(orgId, dismiss.ProjectId, dismiss.RequirementId, RequirementLinkSql.LockRequirementForReview, cancellationToken).ConfigureAwait(false);
            if (head is null)
            {
                return Failure<RequirementLinkReviewRow>(AuthoringErrors.NotFound("no live requirement with that id is visible in this project"));
            }

            if (dismiss.ExpectedVersionId != head.HeadVersionId)
            {
                return Failure<RequirementLinkReviewRow>(AuthoringRequestScope.StalePin(head.HeadVersionId));
            }

            var link = await ReadLinkAsync(orgId, dismiss.ProjectId, dismiss.RequirementId, dismiss.LinkId, cancellationToken).ConfigureAwait(false);
            if (link is null)
            {
                return Failure<RequirementLinkReviewRow>(AuthoringErrors.NotFound("no such link on this requirement in this project"));
            }

            var refusal = CheckPinned(dismiss.PinnedVersionId, link, head.HeadVersionId);
            if (refusal is not null)
            {
                return Failure<RequirementLinkReviewRow>(refusal);
            }

            var inserted = await db.ScalarAsync<Guid?>(
                RequirementLinkSql.InsertReview,
                new
                {
                    id = Guid.CreateVersion7(),
                    org_id = orgId,
                    project_id = dismiss.ProjectId,
                    requirement_id = dismiss.RequirementId,
                    link_id = dismiss.LinkId,
                    pinned_version_id = link.VersionId,
                    reviewed_version_id = head.HeadVersionId,
                    reason = dismiss.Reason,
                    membership_id = dismiss.ReviewedByMembershipId,
                },
                cancellationToken).ConfigureAwait(false);

            if (inserted is not null)
            {
                return Result.Success(Row(dismiss, link, head.HeadVersionId, head.HeadVersionNo, changed: true));
            }

            var existing = await db.ScalarAsync<string?>(
                RequirementLinkSql.ExistingReview,
                new
                {
                    org_id = orgId,
                    requirement_id = dismiss.RequirementId,
                    link_id = dismiss.LinkId,
                    pinned_version_id = link.VersionId,
                    reviewed_version_id = head.HeadVersionId,
                },
                cancellationToken).ConfigureAwait(false);

            if (existing is null)
            {
                return Failure<RequirementLinkReviewRow>(AuthoringErrors.Unavailable());
            }

            return string.Equals(existing, dismiss.Reason, StringComparison.Ordinal)
                ? Result.Success(Row(dismiss, link, head.HeadVersionId, head.HeadVersionNo, changed: false))
                : Failure<RequirementLinkReviewRow>(AuthoringErrors.InvalidTransition("this link was already reviewed for the current version with another reason"));
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return Failure<RequirementLinkReviewRow>(AuthoringErrors.Unavailable());
        }
    }

    private static Error? CheckPinned(Guid pinnedVersionId, ReviewedLink link, Guid headVersionId)
    {
        if (pinnedVersionId != link.VersionId)
        {
            return PinMoved(link.VersionId);
        }

        return link.VersionId == headVersionId
            ? AuthoringErrors.InvalidTransition("the link already pins the current head version")
            : null;
    }

    /// <summary>412 for a link whose pin moved since it was read; the pin it has now is at <c>/current_version_id</c>.</summary>
    private static Error PinMoved(Guid currentVersionId) => new(
        ApiErrorCode.PreconditionFailed,
        "the link's pinned version moved since it was read",
        412,
        Retryable: false,
        Details:
        [
            new ErrorDetail("/pinned_version_id", "stale"),
            new ErrorDetail("/current_version_id", currentVersionId.ToString("D")),
        ]);

    private async Task<ReviewedLink?> ReadLinkAsync(Guid orgId, Guid projectId, Guid requirementId, Guid linkId, CancellationToken cancellationToken) =>
        await db.QuerySingleOrDefaultAsync<ReviewedLink>(
            RequirementLinkSql.LinkById,
            new { org_id = orgId, project_id = projectId, requirement_id = requirementId, id = linkId },
            cancellationToken).ConfigureAwait(false);

    private async Task<LinkHead?> LockLiveHeadAsync(
        Guid orgId,
        Guid projectId,
        Guid requirementId,
        string lockSql,
        CancellationToken cancellationToken)
    {
        var head = await db.QuerySingleOrDefaultAsync<LinkHead>(
            lockSql,
            new { org_id = orgId, project_id = projectId, requirement_id = requirementId },
            cancellationToken).ConfigureAwait(false);
        if (head is null)
        {
            return null;
        }

        head.HeadVersionId = await db.ScalarAsync<Guid>(
            RequirementLinkSql.HeadVersionId,
            new { org_id = orgId, requirement_id = requirementId, head_version_no = head.HeadVersionNo },
            cancellationToken).ConfigureAwait(false);

        return head;
    }

    private static RequirementLinkReviewRow Row(RequirementLinkDismiss dismiss, ReviewedLink link, Guid reviewedVersionId, int reviewedVersionNo, bool changed) =>
        new(dismiss.LinkId, dismiss.RequirementId, link.VersionId, reviewedVersionId, reviewedVersionNo, link.ChecklistItemId, link.ManualTestCaseId, changed);

    private sealed class ReviewedLink
    {
        public Guid LinkId { get; set; }

        public Guid VersionId { get; set; }

        public int VersionNo { get; set; }

        public Guid? ChecklistItemId { get; set; }

        public Guid? ManualTestCaseId { get; set; }
    }
}
