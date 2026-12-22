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
            var pin = new ReviewedPin(relink.ProjectId, relink.RequirementId, relink.LinkId, relink.PinnedVersionId, relink.ExpectedVersionId);
            var opened = await OpenReviewAsync(orgId, pin, cancellationToken).ConfigureAwait(false);
            if (!opened.IsSuccess)
            {
                return Failure<RequirementLinkRow>(opened.Error!);
            }

            var (head, link) = opened.Value;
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
            var pin = new ReviewedPin(dismiss.ProjectId, dismiss.RequirementId, dismiss.LinkId, dismiss.PinnedVersionId, dismiss.ExpectedVersionId);
            var opened = await OpenReviewAsync(orgId, pin, cancellationToken).ConfigureAwait(false);
            if (!opened.IsSuccess)
            {
                return Failure<RequirementLinkReviewRow>(opened.Error!);
            }

            var (head, link) = opened.Value;
            return await RecordReviewAsync(orgId, dismiss, head, link, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return Failure<RequirementLinkReviewRow>(AuthoringErrors.Unavailable());
        }
    }

    /// <summary>
    /// What relink and dismiss share, in refusal order: lock the requirement row, require the head the caller read,
    /// then the link and the pin the caller read.
    /// </summary>
    private async Task<Result<(LinkHead Head, ReviewedLink Link)>> OpenReviewAsync(
        Guid orgId,
        ReviewedPin pin,
        CancellationToken cancellationToken)
    {
        await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);

        var head = await LockHeadAsync(orgId, pin.ProjectId, pin.RequirementId, RequirementLinkSql.LockRequirementForReview, cancellationToken).ConfigureAwait(false);
        if (head is null)
        {
            return Failure<(LinkHead, ReviewedLink)>(AuthoringErrors.NotFound("no live requirement with that id is visible in this project"));
        }

        if (pin.ExpectedVersionId != head.HeadVersionId)
        {
            return Failure<(LinkHead, ReviewedLink)>(AuthoringRequestScope.StalePin(head.HeadVersionId));
        }

        var link = await db.QuerySingleOrDefaultAsync<ReviewedLink>(
            RequirementLinkSql.LinkById,
            new { org_id = orgId, project_id = pin.ProjectId, requirement_id = pin.RequirementId, id = pin.LinkId },
            cancellationToken).ConfigureAwait(false);
        if (link is null)
        {
            return Failure<(LinkHead, ReviewedLink)>(AuthoringErrors.NotFound("no such link on this requirement in this project"));
        }

        return CheckPinned(pin.PinnedVersionId, link, head.HeadVersionId) is { } refusal
            ? Failure<(LinkHead, ReviewedLink)>(refusal)
            : Result.Success((head, link));
    }

    private async Task<Result<RequirementLinkReviewRow>> RecordReviewAsync(
        Guid orgId,
        RequirementLinkDismiss dismiss,
        LinkHead head,
        ReviewedLink link,
        CancellationToken cancellationToken)
    {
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

    private static RequirementLinkReviewRow Row(RequirementLinkDismiss dismiss, ReviewedLink link, Guid reviewedVersionId, int reviewedVersionNo, bool changed) =>
        new(dismiss.LinkId, dismiss.RequirementId, link.VersionId, reviewedVersionId, reviewedVersionNo, link.ChecklistItemId, link.ManualTestCaseId, changed);

    private readonly record struct ReviewedPin(Guid ProjectId, Guid RequirementId, Guid LinkId, Guid PinnedVersionId, Guid ExpectedVersionId);

    private sealed class ReviewedLink
    {
        public Guid LinkId { get; set; }

        public Guid VersionId { get; set; }

        public int VersionNo { get; set; }

        public Guid? ChecklistItemId { get; set; }

        public Guid? ManualTestCaseId { get; set; }
    }
}
