using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>A child whose parent issue has not been imported yet; re-tried after every later page.</summary>
/// <param name="ChildProviderId">The provider id of the child issue.</param>
/// <param name="ParentProviderId">The provider id of the parent issue it names.</param>
internal sealed record PendingParent(string ChildProviderId, string ParentProviderId);

/// <summary>What one page wrote.</summary>
internal sealed class ImportTally
{
    /// <summary>Requirement rows created (stories, epics and acceptance criteria).</summary>
    public int Created { get; set; }

    /// <summary>Requirement rows that received a new version or a changed identity.</summary>
    public int Updated { get; set; }

    /// <summary>Issues whose requirement needed no write beyond <c>last_seen_at</c>.</summary>
    public int Unchanged { get; set; }

    /// <summary>Bugs and other issues kept as tracker items only.</summary>
    public int ItemsOnly { get; set; }

    /// <summary>Issues a source returned without a usable identity.</summary>
    public int Skipped { get; set; }
}

/// <summary>The outcome of one page: what was written and which children still wait for their parent.</summary>
/// <param name="Tally">The counts.</param>
/// <param name="Unresolved">Children whose parent is not imported yet.</param>
internal sealed record PageOutcome(ImportTally Tally, IReadOnlyList<PendingParent> Unresolved);

/// <summary>
/// Writes one page of issues on the caller's open tenant transaction. Tracker items are upserted by provider id; a story
/// or epic becomes a requirement through <see cref="RequirementWriter"/> with source <c>tracker</c>, and a new version is
/// appended only when the tracker's text changed and differs from the head. A requirement a person edited while the
/// tracker stayed the same is left alone, and a hidden one is never brought back.
/// </summary>
/// <param name="db">The tenant-scoped database.</param>
/// <param name="requirements">The one code path that writes requirements and versions.</param>
/// <param name="time">The clock for <c>last_seen_at</c>.</param>
internal sealed class TrackerImportPageWriter(ITenantDb db, RequirementWriter requirements, TimeProvider time)
{
    private const string ImportSource = "tracker";

    /// <summary>Applies the page; the first refusal of the requirement writer fails the page and the caller's rollback undoes it.</summary>
    /// <param name="scope">The connection, project and author of the import.</param>
    /// <param name="issues">The page's issues as the source produced them.</param>
    /// <param name="retry">Children of earlier pages that still wait for a parent.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async ValueTask<Result<PageOutcome>> ApplyAsync(
        ImportScope scope,
        IReadOnlyList<ImportedIssue> issues,
        IReadOnlyList<PendingParent> retry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(issues);
        ArgumentNullException.ThrowIfNull(retry);

        var tally = new ImportTally();
        var unresolved = new Dictionary<string, PendingParent>(StringComparer.Ordinal);
        var now = time.GetUtcNow();

        // Epics first, so a story of the same page finds its parent without waiting for a later page.
        var cleaned = issues.Select(TrackerIssueShape.Clean).ToList();
        tally.Skipped = cleaned.Count(issue => issue is null);
        foreach (var issue in cleaned.OfType<ImportedIssue>().OrderBy(issue => issue.Kind == TrackerItemKind.Epic ? 0 : 1))
        {
            var applied = await ApplyIssueAsync(scope, issue, now, tally, unresolved, cancellationToken).ConfigureAwait(false);
            if (!applied.IsSuccess)
            {
                return Result.Failure<PageOutcome>(applied.Error!);
            }
        }

        foreach (var pending in retry)
        {
            var linked = await RetryParentAsync(scope, pending, tally, cancellationToken).ConfigureAwait(false);
            if (!linked.IsSuccess)
            {
                return Result.Failure<PageOutcome>(linked.Error!);
            }

            if (linked.Value is false && !unresolved.ContainsKey(pending.ChildProviderId))
            {
                unresolved[pending.ChildProviderId] = pending;
            }
        }

        return Result.Success(new PageOutcome(tally, [.. unresolved.Values]));
    }

    private async ValueTask<Result> ApplyIssueAsync(
        ImportScope scope,
        ImportedIssue issue,
        DateTimeOffset now,
        ImportTally tally,
        Dictionary<string, PendingParent> unresolved,
        CancellationToken cancellationToken)
    {
        var hash = TrackerIssueShape.Hash(issue);
        var item = await db.QuerySingleOrDefaultAsync<TrackerItemUpsertRow>(
            TrackerImportSql.UpsertItem,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = scope.OrgId,
                project_id = scope.ProjectId,
                connection_id = scope.ConnectionId,
                provider_id = issue.ProviderId,
                provider_key = issue.Key,
                kind = TrackerIssueShape.KindCode(issue.Kind),
                url = issue.Url,
                content_hash = hash,
                now,
            },
            cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("the tracker item upsert returned no row");

        if (issue.Kind is TrackerItemKind.Bug or TrackerItemKind.Other)
        {
            tally.ItemsOnly++;
            return Result.Success();
        }

        var parent = await ResolveParentAsync(scope, issue.ParentProviderId, cancellationToken).ConfigureAwait(false);
        if (issue.ParentProviderId is not null && parent is null)
        {
            unresolved[issue.ProviderId] = new PendingParent(issue.ProviderId, issue.ParentProviderId);
        }

        var existing = await db.QuerySingleOrDefaultAsync<ImportedRequirementRow>(
            TrackerImportSql.RequirementOfItem,
            new { org_id = scope.OrgId, project_id = scope.ProjectId, item_id = item.Id },
            cancellationToken).ConfigureAwait(false);

        var changed = item.PreviousHash != hash;
        var written = existing is null
            ? await CreateStoryAsync(scope, issue, item.Id, parent, cancellationToken).ConfigureAwait(false)
            : await UpdateStoryAsync(scope, issue, existing, parent, changed, tally, cancellationToken).ConfigureAwait(false);
        if (!written.IsSuccess)
        {
            return Result.Failure(written.Error!);
        }

        if (existing is null)
        {
            tally.Created++;
        }

        if (written.Value is { } storyId && issue.Kind == TrackerItemKind.Story && (existing is null || changed))
        {
            return await ReconcileAcceptanceAsync(scope, issue, item.Id, storyId, tally, cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }

    private async ValueTask<Result<Guid?>> CreateStoryAsync(
        ImportScope scope,
        ImportedIssue issue,
        Guid itemId,
        Guid? parent,
        CancellationToken cancellationToken)
    {
        var created = await requirements.CreateAsync(
            scope.OrgId,
            new RequirementCreate(
                scope.ProjectId,
                RequirementKindOf(issue.Kind),
                issue.Title,
                RequirementRules.IsExternalRef(issue.Key) ? issue.Key : null,
                null,
                parent,
                issue.Body,
                ImportSource,
                scope.MembershipId,
                null,
                itemId),
            cancellationToken).ConfigureAwait(false);

        return created.IsSuccess ? Result.Success<Guid?>(created.Value.RequirementId) : Result.Failure<Guid?>(created.Error!);
    }

    /// <returns>The requirement id when it is live, null when a person hid it (it stays hidden), else the failure.</returns>
    private async ValueTask<Result<Guid?>> UpdateStoryAsync(
        ImportScope scope,
        ImportedIssue issue,
        ImportedRequirementRow existing,
        Guid? parent,
        bool trackerChanged,
        ImportTally tally,
        CancellationToken cancellationToken)
    {
        if (existing.Deleted)
        {
            tally.Unchanged++;
            return Result.Success<Guid?>(null);
        }

        var current = new RequirementIdentity(existing.Kind, existing.Title, existing.ExternalRef, existing.FeatureNodeId, existing.ParentRequirementId);
        var wanted = await WantedIdentityAsync(scope, issue, existing, current, parent, trackerChanged, cancellationToken).ConfigureAwait(false);
        var bodyChanged = trackerChanged && RequirementRules.ContentHash(issue.Body) != existing.ContentHash;
        if (wanted == current && !bodyChanged)
        {
            tally.Unchanged++;
            return Result.Success<Guid?>(existing.Id);
        }

        var updated = await requirements.UpdateAsync(
            scope.OrgId,
            scope.ProjectId,
            existing.Id,
            existing.RowVersion,
            wanted,
            current,
            bodyChanged ? issue.Body : existing.Body,
            ImportSource,
            scope.MembershipId,
            null,
            cancellationToken).ConfigureAwait(false);
        if (!updated.IsSuccess)
        {
            return Result.Failure<Guid?>(updated.Error!);
        }

        tally.Updated++;
        return Result.Success<Guid?>(existing.Id);
    }

    // A changed issue rewrites its title, reference and parent; an unchanged one only fills a parent that was missing, so
    // a requirement a person re-titled or re-parented is not reverted by the next import of the same tracker text.
    private async ValueTask<RequirementIdentity> WantedIdentityAsync(
        ImportScope scope,
        ImportedIssue issue,
        ImportedRequirementRow existing,
        RequirementIdentity current,
        Guid? parent,
        bool trackerChanged,
        CancellationToken cancellationToken)
    {
        var linkParent = parent is not null
            && (trackerChanged || existing.ParentRequirementId is null)
            && parent != existing.ParentRequirementId
            && !await WouldCloseLoopAsync(scope, existing.Id, parent.Value, cancellationToken).ConfigureAwait(false);
        var withParent = linkParent ? current with { ParentRequirementId = parent } : current;

        return trackerChanged
            ? withParent with
            {
                Kind = RequirementKindOf(issue.Kind),
                Title = issue.Title,
                ExternalRef = RequirementRules.IsExternalRef(issue.Key) ? issue.Key : null,
            }
            : withParent;
    }

    private async ValueTask<Result> ReconcileAcceptanceAsync(
        ImportScope scope,
        ImportedIssue issue,
        Guid itemId,
        Guid storyId,
        ImportTally tally,
        CancellationToken cancellationToken)
    {
        var children = await db.QueryAsync<ImportedRequirementRow>(
            TrackerImportSql.AcceptanceOfItem,
            new { org_id = scope.OrgId, project_id = scope.ProjectId, item_id = itemId },
            cancellationToken).ConfigureAwait(false);
        var byRef = new Dictionary<string, ImportedRequirementRow>(StringComparer.Ordinal);
        foreach (var child in children.Where(child => child.ExternalRef is not null))
        {
            byRef.TryAdd(child.ExternalRef!, child);
        }

        for (var index = 0; index < issue.AcceptanceCriteria.Count; index++)
        {
            var label = TrackerIssueShape.AcceptanceRef(issue.Key, index + 1);
            var found = label is not null && byRef.TryGetValue(label, out var row) ? row : null;
            var written = await WriteCriterionAsync(scope, itemId, storyId, label, issue.AcceptanceCriteria[index], found, tally, cancellationToken).ConfigureAwait(false);
            if (!written.IsSuccess)
            {
                return written;
            }
        }

        return Result.Success();
    }

    private async ValueTask<Result> WriteCriterionAsync(
        ImportScope scope,
        Guid itemId,
        Guid storyId,
        string? label,
        string text,
        ImportedRequirementRow? found,
        ImportTally tally,
        CancellationToken cancellationToken)
    {
        var title = TrackerIssueShape.AcceptanceTitle(text);
        if (found is null)
        {
            var created = await requirements.CreateAsync(
                scope.OrgId,
                new RequirementCreate(scope.ProjectId, "acceptance_criterion", title, label, null, storyId, text, ImportSource, scope.MembershipId, null, itemId),
                cancellationToken).ConfigureAwait(false);
            tally.Created += created.IsSuccess ? 1 : 0;

            return created.IsSuccess ? Result.Success() : Result.Failure(created.Error!);
        }

        if (found.Deleted || RequirementRules.ContentHash(text) == found.ContentHash)
        {
            return Result.Success();
        }

        var current = new RequirementIdentity(found.Kind, found.Title, found.ExternalRef, found.FeatureNodeId, found.ParentRequirementId);
        var updated = await requirements.UpdateAsync(
            scope.OrgId,
            scope.ProjectId,
            found.Id,
            found.RowVersion,
            current with { Title = title },
            current,
            text,
            ImportSource,
            scope.MembershipId,
            null,
            cancellationToken).ConfigureAwait(false);
        tally.Updated += updated.IsSuccess ? 1 : 0;

        return updated.IsSuccess ? Result.Success() : Result.Failure(updated.Error!);
    }

    /// <returns>True when the child now has its parent or needs none, false when the parent is still missing.</returns>
    private async ValueTask<Result<bool>> RetryParentAsync(
        ImportScope scope,
        PendingParent pending,
        ImportTally tally,
        CancellationToken cancellationToken)
    {
        var parent = await ResolveParentAsync(scope, pending.ParentProviderId, cancellationToken).ConfigureAwait(false);
        if (parent is null)
        {
            return Result.Success(false);
        }

        var itemId = await db.ScalarAsync<Guid?>(
            TrackerImportSql.ItemOfProviderId,
            new { org_id = scope.OrgId, project_id = scope.ProjectId, connection_id = scope.ConnectionId, provider_id = pending.ChildProviderId },
            cancellationToken).ConfigureAwait(false);
        var child = itemId is null
            ? null
            : await db.QuerySingleOrDefaultAsync<ImportedRequirementRow>(
                TrackerImportSql.RequirementOfItem,
                new { org_id = scope.OrgId, project_id = scope.ProjectId, item_id = itemId },
                cancellationToken).ConfigureAwait(false);

        if (child is null || child.Deleted || child.ParentRequirementId is not null
            || await WouldCloseLoopAsync(scope, child.Id, parent.Value, cancellationToken).ConfigureAwait(false))
        {
            return Result.Success(true);
        }

        var current = new RequirementIdentity(child.Kind, child.Title, child.ExternalRef, child.FeatureNodeId, child.ParentRequirementId);
        var linked = await requirements.UpdateAsync(
            scope.OrgId, scope.ProjectId, child.Id, child.RowVersion, current with { ParentRequirementId = parent }, current,
            child.Body, ImportSource, scope.MembershipId, null, cancellationToken).ConfigureAwait(false);
        if (!linked.IsSuccess)
        {
            return Result.Failure<bool>(linked.Error!);
        }

        tally.Updated++;
        return Result.Success(true);
    }

    private async ValueTask<Guid?> ResolveParentAsync(ImportScope scope, string? parentProviderId, CancellationToken cancellationToken) =>
        parentProviderId is null
            ? null
            : await db.ScalarAsync<Guid?>(
                TrackerImportSql.RequirementOfProviderId,
                new { org_id = scope.OrgId, project_id = scope.ProjectId, connection_id = scope.ConnectionId, provider_id = parentProviderId },
                cancellationToken).ConfigureAwait(false);

    private async ValueTask<bool> WouldCloseLoopAsync(ImportScope scope, Guid childId, Guid proposedParent, CancellationToken cancellationToken) =>
        await db.ScalarAsync<bool>(
            TrackerImportSql.WouldCloseLoop,
            new { org_id = scope.OrgId, project_id = scope.ProjectId, child_id = childId, proposed_parent = proposedParent },
            cancellationToken).ConfigureAwait(false);

    private static string RequirementKindOf(TrackerItemKind kind) => kind == TrackerItemKind.Epic ? "epic" : "user_story";
}

/// <summary>The identity of an import: the tenant, the connection's project, the connection and the acting member.</summary>
/// <param name="OrgId">The open scope's organization.</param>
/// <param name="ProjectId">The connection's project: the only project requirements are written in.</param>
/// <param name="ConnectionId">The connection the issues are read through.</param>
/// <param name="MembershipId">The acting member, or null for a service principal.</param>
internal sealed record ImportScope(Guid OrgId, Guid ProjectId, Guid ConnectionId, Guid? MembershipId);
