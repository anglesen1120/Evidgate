using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Npgsql;

namespace Evidgate.Modules.Authoring.Application;

/// <summary>The fields of a new requirement and its first version.</summary>
/// <param name="ProjectId">The project the requirement belongs to.</param>
/// <param name="Kind">One of <see cref="RequirementRules.Kinds"/>.</param>
/// <param name="Title">Title, 1..200 code points after NFC.</param>
/// <param name="ExternalRef">Optional label of the catalog reference alphabet.</param>
/// <param name="FeatureNodeId">Optional live feature node of the same project.</param>
/// <param name="ParentRequirementId">Optional live parent of the same project.</param>
/// <param name="Body">First body; may be empty, at most 20 000 code points after NFC.</param>
/// <param name="Source">One of <see cref="RequirementRules.Sources"/>.</param>
/// <param name="AuthorMembershipId">The author, or null for a service principal.</param>
/// <param name="Reason">Optional reason, 1..500 code points.</param>
/// <param name="TrackerItemId">Optional tracker item of the same project the requirement was imported from; set once at insert.</param>
internal sealed record RequirementCreate(
    Guid ProjectId,
    string Kind,
    string Title,
    string? ExternalRef,
    Guid? FeatureNodeId,
    Guid? ParentRequirementId,
    string Body,
    string Source,
    Guid? AuthorMembershipId,
    string? Reason,
    Guid? TrackerItemId = null);

/// <summary>The head a write produced: the version it appended and the row version to send as the next <c>If-Match</c>.</summary>
/// <param name="RequirementId">The stable identity.</param>
/// <param name="VersionId">The appended version row.</param>
/// <param name="VersionNo">Its number, which is also the new head number.</param>
/// <param name="RowVersion">The identity row's version after the write (the concurrency token).</param>
/// <param name="ContentHash">The body hash of the appended version.</param>
internal sealed record RequirementHead(Guid RequirementId, Guid VersionId, int VersionNo, int RowVersion, string ContentHash);

/// <summary>
/// The one code path that creates a requirement or appends a version (migration 0132). It never opens, commits or
/// rolls back a transaction: both rows of a write run on the caller's tenant transaction, so a refusal or rollback
/// leaves neither a moved head nor an orphan version. Two writers of one requirement serialize on the row lock of
/// <see cref="RequirementSql.AdvanceHead"/>; the loser sees a moved row version and is answered as stale.
/// </summary>
internal sealed partial class RequirementWriter(ITenantDb db, ITenantScopeAccessor scopes)
{
    /// <summary>Creates a requirement and its version 1.</summary>
    /// <param name="orgId">The tenant; must equal the open scope's organization.</param>
    /// <param name="create">The fields.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async ValueTask<Result<RequirementHead>> CreateAsync(
        Guid orgId,
        RequirementCreate create,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(create);
        EnsureScope(orgId);

        var shape = CheckIdentityShape(new RequirementIdentity(create.Kind, create.Title, create.ExternalRef, create.FeatureNodeId, create.ParentRequirementId));
        if (!shape.IsSuccess)
        {
            return Result.Failure<RequirementHead>(shape.Error!);
        }

        if (CheckVersionFields(create.Body, create.Source, create.Reason) is { } refusal)
        {
            return refusal;
        }

        var identity = shape.Value;
        if (await CheckReferencesAsync(orgId, create.ProjectId, null, identity, null, cancellationToken).ConfigureAwait(false) is { } missing)
        {
            return Result.Failure<RequirementHead>(missing);
        }

        try
        {
            await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);

            var requirementId = Guid.CreateVersion7();
            var rowVersion = await db.ScalarAsync<int>(
                RequirementSql.InsertRequirement,
                new
                {
                    id = requirementId,
                    org_id = orgId,
                    project_id = create.ProjectId,
                    kind = identity.Kind,
                    title = identity.Title,
                    external_ref = identity.ExternalRef,
                    feature_node_id = identity.FeatureNodeId,
                    parent_requirement_id = identity.ParentRequirementId,
                    tracker_item_id = create.TrackerItemId,
                },
                cancellationToken).ConfigureAwait(false);

            var (versionId, hash) = await InsertVersionAsync(orgId, create.ProjectId, requirementId, 1, create.Body, create.Source, create.AuthorMembershipId, create.Reason, cancellationToken).ConfigureAwait(false);

            return Result.Success(new RequirementHead(requirementId, versionId, 1, rowVersion, hash));
        }
        catch (PostgresException exception) when (ToError(exception) is { } error)
        {
            return Result.Failure<RequirementHead>(error);
        }
    }

    /// <summary>
    /// Appends the next version of a requirement. <paramref name="expectedRowVersion"/> is the row version the caller
    /// read (the <c>If-Match</c>); a restore is this call with the restored body, so history only ever grows.
    /// </summary>
    /// <param name="orgId">The tenant; must equal the open scope's organization.</param>
    /// <param name="projectId">The project the requirement must belong to.</param>
    /// <param name="requirementId">The requirement.</param>
    /// <param name="expectedRowVersion">The row version the caller based the edit on.</param>
    /// <param name="body">The new body.</param>
    /// <param name="source">One of <see cref="RequirementRules.Sources"/>.</param>
    /// <param name="authorMembershipId">The author, or null for a service principal.</param>
    /// <param name="reason">Optional reason.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async ValueTask<Result<RequirementHead>> AppendVersionAsync(
        Guid orgId,
        Guid projectId,
        Guid requirementId,
        int expectedRowVersion,
        string body,
        string source,
        Guid? authorMembershipId,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        return await AppendCoreAsync(orgId, projectId, requirementId, expectedRowVersion, body, source, authorMembershipId, reason, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(Guid VersionId, string Hash)> InsertVersionAsync(
        Guid orgId,
        Guid projectId,
        Guid requirementId,
        int versionNo,
        string body,
        string source,
        Guid? authorMembershipId,
        string? reason,
        CancellationToken cancellationToken)
    {
        RequirementRules.TryNormalizeBody(body, out var normalized);
        var hash = RequirementRules.ContentHash(normalized);
        var versionId = Guid.CreateVersion7();

        await db.ExecuteAsync(
            RequirementSql.InsertVersion,
            new
            {
                id = versionId,
                org_id = orgId,
                project_id = projectId,
                requirement_id = requirementId,
                version_no = versionNo,
                body = normalized,
                content_hash = hash,
                source,
                author_membership_id = authorMembershipId,
                reason = AuthoringText.Normalize(reason),
            },
            cancellationToken).ConfigureAwait(false);

        return (versionId, hash);
    }

    /// <summary>Validates the three fields every version carries; the body is checked after NFC.</summary>
    private static Result<RequirementHead>? CheckVersionFields(string? body, string? source, string? reason)
    {
        if (!RequirementRules.IsStorable(body) || !RequirementRules.IsStorable(reason))
        {
            return Refuse(RequirementRules.IsStorable(body) ? "/reason" : "/body", "invalid_text", "the text holds a NUL or an unpaired surrogate");
        }

        if (body is null)
        {
            return Refuse("/body", "required", "the body is required");
        }

        if (!RequirementRules.TryNormalizeBody(body, out _))
        {
            return Refuse("/body", "length", "the body is longer than 20000 characters");
        }

        if (!RequirementRules.IsSource(source))
        {
            return Refuse("/source", "unknown", "the source is not one of manual, import, tracker, ai");
        }

        var normalizedReason = AuthoringText.Normalize(reason);
        if (normalizedReason is not null
            && (normalizedReason.Length == 0 || !AuthoringText.Fits(normalizedReason, RequirementRules.MaximumReasonCodePoints)))
        {
            return Refuse("/reason", "length", "the reason must be 1 to 500 characters");
        }

        return null;
    }

    private static Result<RequirementHead> Refuse(string path, string reason, string message) =>
        Result.Failure<RequirementHead>(AuthoringErrors.Invalid(path, reason, message));

    private async Task<bool> ExistsAsync(string sql, Guid orgId, Guid projectId, Guid id, CancellationToken cancellationToken) =>
        await db.ScalarAsync<bool>(sql, new { org_id = orgId, project_id = projectId, id }, cancellationToken).ConfigureAwait(false);

    private void EnsureScope(Guid orgId)
    {
        if (scopes.Require().OrgId != orgId)
        {
            throw new ArgumentException("the open tenant scope belongs to another organization", nameof(orgId));
        }
    }

    private sealed class HeadAdvance
    {
        public int HeadVersionNo { get; set; }

        public int Version { get; set; }
    }

    private sealed class HeadState
    {
        public int Version { get; set; }

        public bool Deleted { get; set; }
    }
}
