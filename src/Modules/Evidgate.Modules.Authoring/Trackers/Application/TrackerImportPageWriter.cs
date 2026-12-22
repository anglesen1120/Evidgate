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

    /// <summary>Issues the source sent for committed pages, dropped ones included.</summary>
    public int Read { get; set; }

    /// <summary>Requirements this page created, for its audit entries; a run's total does not collect them.</summary>
    public List<Guid> CreatedIds { get; } = [];

    /// <summary>Requirements this page changed (a new version, a new title, key, label or parent).</summary>
    public List<Guid> UpdatedIds { get; } = [];

    internal void MarkCreated(Guid requirementId)
    {
        Created++;
        CreatedIds.Add(requirementId);
    }

    internal void MarkUpdated(Guid requirementId)
    {
        Updated++;
        UpdatedIds.Add(requirementId);
    }
}

/// <summary>
/// The outcome of one page: what was written, which children still wait for their parent, and how many links this
/// transaction held back for a further short unit (<see cref="Deferred"/> is zero unless the link bound was reached).
/// </summary>
/// <param name="Tally">The counts.</param>
/// <param name="Unresolved">Children whose parent is not imported yet.</param>
/// <param name="Deferred">Waiting children whose parent is known but whose link did not fit this unit.</param>
internal sealed record PageOutcome(ImportTally Tally, IReadOnlyList<PendingParent> Unresolved, int Deferred = 0);

/// <summary>
/// Writes one page of issues on the caller's open tenant transaction. Tracker items are upserted by provider id; a story
/// or epic becomes a requirement through <see cref="RequirementWriter"/> with source <c>tracker</c>, and a new version is
/// appended only when the tracker's text changed and differs from the head. A requirement a person edited while the
/// tracker stayed the same is left alone, and a hidden one is never brought back.
/// </summary>
/// <param name="db">The tenant-scoped database.</param>
/// <param name="requirements">The one code path that writes requirements and versions.</param>
internal sealed partial class TrackerImportPageWriter(ITenantDb db, RequirementWriter requirements)
{
    private const string ImportSource = "tracker";

    /// <summary>Applies the page; the first refusal of the requirement writer fails the page and the caller's rollback undoes it.</summary>
    /// <param name="scope">The connection, project and author of the import.</param>
    /// <param name="issues">The page's issues as the source produced them.</param>
    /// <param name="retry">Children of earlier pages that still wait for a parent.</param>
    /// <param name="maxLinks">The most parent links this transaction writes; the rest are left pending.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async ValueTask<Result<PageOutcome>> ApplyAsync(
        ImportScope scope,
        IReadOnlyList<ImportedIssue> issues,
        IReadOnlyList<PendingParent> retry,
        int maxLinks,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(issues);
        ArgumentNullException.ThrowIfNull(retry);

        var tally = new ImportTally();
        var unresolved = new Dictionary<string, PendingParent>(StringComparer.Ordinal);

        var cleaned = issues.Select(TrackerIssueShape.Clean).ToList();
        tally.Skipped = cleaned.Count(issue => issue is null);
        var usable = cleaned.OfType<ImportedIssue>().ToList();

        // Epics first, so a story of the same page finds its parent without waiting for a later page.
        foreach (var epic in usable.Where(issue => issue.Kind == TrackerItemKind.Epic))
        {
            var epicParent = await ResolveParentAsync(scope, epic.ParentProviderId, cancellationToken).ConfigureAwait(false);
            var epicApplied = await ApplyIssueAsync(scope, epic, epicParent, tally, unresolved, cancellationToken).ConfigureAwait(false);
            if (!epicApplied.IsSuccess)
            {
                return Result.Failure<PageOutcome>(epicApplied.Error!);
            }
        }

        // One lookup for every parent the other issues name, instead of one query per issue.
        var others = usable.Where(issue => issue.Kind != TrackerItemKind.Epic).ToList();
        var parents = await ResolveParentsAsync(scope, others.Select(issue => issue.ParentProviderId), cancellationToken).ConfigureAwait(false);
        foreach (var issue in others)
        {
            var applied = await ApplyIssueAsync(scope, issue, ParentOf(parents, issue.ParentProviderId), tally, unresolved, cancellationToken).ConfigureAwait(false);
            if (!applied.IsSuccess)
            {
                return Result.Failure<PageOutcome>(applied.Error!);
            }
        }

        var linked = await LinkWaitingAsync(scope, StillNamed(retry, usable), unresolved, tally, maxLinks, cancellationToken).ConfigureAwait(false);
        return linked.IsSuccess
            ? Result.Success(new PageOutcome(tally, [.. unresolved.Values], linked.Value))
            : Result.Failure<PageOutcome>(linked.Error!);
    }

    private async ValueTask<Result> ApplyIssueAsync(
        ImportScope scope,
        ImportedIssue issue,
        Guid? parent,
        ImportTally tally,
        Dictionary<string, PendingParent> unresolved,
        CancellationToken cancellationToken)
    {
        var hash = TrackerIssueShape.Hash(issue);
        var item = await UpsertItemAsync(scope, issue, hash, cancellationToken).ConfigureAwait(false);

        if (issue.Kind is TrackerItemKind.Bug or TrackerItemKind.Other)
        {
            tally.ItemsOnly++;
            return Result.Success();
        }

        var existing = await db.QuerySingleOrDefaultAsync<ImportedRequirementRow>(
            TrackerImportSql.RequirementOfItem,
            new { org_id = scope.OrgId, project_id = scope.ProjectId, connection_id = scope.ConnectionId, item_id = item.Id },
            cancellationToken).ConfigureAwait(false);

        var changed = item.PreviousHash != hash;
        var desired = DesiredParent(existing, parent, issue.ParentProviderId, changed);

        // A child with no parent yet waits for one; an unchanged issue that already has a parent keeps it as it is.
        if (issue.ParentProviderId is not null && desired is null)
        {
            unresolved[issue.ProviderId] = new PendingParent(issue.ProviderId, issue.ParentProviderId);
        }

        var written = existing is null
            ? await CreateStoryAsync(scope, issue, item.Id, desired, cancellationToken).ConfigureAwait(false)
            : await UpdateStoryAsync(scope, issue, existing, desired, changed, tally, cancellationToken).ConfigureAwait(false);
        if (!written.IsSuccess)
        {
            return Result.Failure(written.Error!);
        }

        if (existing is null)
        {
            tally.MarkCreated(written.Value!.Value);
        }

        if (written.Value is { } storyId && issue.Kind == TrackerItemKind.Story && (existing is null || changed))
        {
            return await ReconcileAcceptanceAsync(scope, issue, item.Id, storyId, tally, cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }

    // A changed issue follows the tracker: the resolved parent, or null when it is not imported yet. An old parent the
    // tracker itself imported is dropped when the tracker now names another; a parent a person chose stays. An unchanged
    // issue only fills a missing parent, so a person's edit is not reverted by the next import of the same tracker text.
    private static Guid? DesiredParent(ImportedRequirementRow? existing, Guid? parent, string? trackerParentProviderId, bool changed)
    {
        if (existing is null || !changed)
        {
            return existing?.ParentRequirementId ?? parent;
        }

        if (parent is not null)
        {
            return parent;
        }

        var importedOldParent = existing.ParentRequirementId is not null
            && existing.ImportedParentProviderId is not null
            && existing.ImportedParentProviderId != trackerParentProviderId;

        return importedOldParent ? null : existing.ParentRequirementId;
    }

    private async ValueTask<TrackerItemUpsertRow> UpsertItemAsync(
        ImportScope scope,
        ImportedIssue issue,
        string hash,
        CancellationToken cancellationToken) =>
        await db.QuerySingleOrDefaultAsync<TrackerItemUpsertRow>(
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
                title = TrackerIssueShape.StoredTitle(issue.Title),
                url = issue.Url,
                is_open = issue.IsOpen,
                content_hash = hash,
                selection_hash = scope.SelectionHash,
            },
            cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("the tracker item upsert returned no row");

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
        Guid? desiredParent,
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
        var wanted = await WantedIdentityAsync(scope, issue, existing, current, desiredParent, trackerChanged, cancellationToken).ConfigureAwait(false);
        var bodyChanged = trackerChanged && RequirementRules.ContentHash(issue.Body) != existing.ContentHash;
        if (wanted == current && !bodyChanged)
        {
            tally.Unchanged++;
            return Result.Success<Guid?>(existing.Id);
        }

        var written = await WriteEditAsync(scope, existing.Id, existing.RowVersion, wanted, current, bodyChanged ? issue.Body : null, cancellationToken).ConfigureAwait(false);
        if (!written.IsSuccess)
        {
            return Result.Failure<Guid?>(written.Error!);
        }

        tally.MarkUpdated(existing.Id);
        return Result.Success<Guid?>(existing.Id);
    }

    /// <summary>
    /// Writes an identity change. A new body appends a version; an identity-only change moves the head without one, so a
    /// re-titled or re-parented requirement does not gain a version row the tracker never supplied.
    /// </summary>
    private async ValueTask<Result> WriteEditAsync(
        ImportScope scope,
        Guid requirementId,
        int rowVersion,
        RequirementIdentity wanted,
        RequirementIdentity current,
        string? newBody,
        CancellationToken cancellationToken)
    {
        if (newBody is null)
        {
            return await requirements.UpdateIdentityAsync(scope.OrgId, scope.ProjectId, requirementId, rowVersion, wanted, current, cancellationToken).ConfigureAwait(false);
        }

        var updated = await requirements.UpdateAsync(
            scope.OrgId, scope.ProjectId, requirementId, rowVersion, wanted, current, newBody, ImportSource, scope.MembershipId, null, cancellationToken).ConfigureAwait(false);
        return updated.IsSuccess ? Result.Success() : Result.Failure(updated.Error!);
    }

    private async ValueTask<RequirementIdentity> WantedIdentityAsync(
        ImportScope scope,
        ImportedIssue issue,
        ImportedRequirementRow existing,
        RequirementIdentity current,
        Guid? desiredParent,
        bool trackerChanged,
        CancellationToken cancellationToken)
    {
        var appliedParent = current.ParentRequirementId;
        if (desiredParent != current.ParentRequirementId
            && (desiredParent is null || !await WouldCloseLoopAsync(scope, existing.Id, desiredParent.Value, cancellationToken).ConfigureAwait(false)))
        {
            appliedParent = desiredParent;
        }

        var withParent = current with { ParentRequirementId = appliedParent };

        return trackerChanged
            ? withParent with
            {
                Kind = RequirementKindOf(issue.Kind),
                Title = issue.Title,
                ExternalRef = RequirementRules.IsExternalRef(issue.Key) ? issue.Key : null,
            }
            : withParent;
    }

    /// <summary>
    /// Matches the issue's criteria to the criteria already imported for this story: first by body text hash (an
    /// unchanged criterion keeps its row and its ordinal, whatever the order), then pairing the leftovers by ordinal.
    /// A matched row keeps the ordinal in its label and only the key prefix follows a rename; a new criterion takes a
    /// free ordinal, so a reorder or a removal never rewrites a neighbour.
    /// </summary>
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
            new { org_id = scope.OrgId, project_id = scope.ProjectId, item_id = itemId, story_id = storyId },
            cancellationToken).ConfigureAwait(false);

        foreach (var match in CriterionMatcher.Match(issue.Key, issue.AcceptanceCriteria, children))
        {
            var written = await WriteCriterionAsync(scope, itemId, storyId, match.Label, match.Text, match.Found, tally, cancellationToken).ConfigureAwait(false);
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
            if (!created.IsSuccess)
            {
                return Result.Failure(created.Error!);
            }

            tally.MarkCreated(created.Value.RequirementId);
            return Result.Success();
        }

        if (found.Deleted)
        {
            return Result.Success();
        }

        var bodyChanged = RequirementRules.ContentHash(text) != found.ContentHash;
        var relabelled = label is not null && found.ExternalRef != label;
        if (!bodyChanged && !relabelled)
        {
            return Result.Success();
        }

        var current = new RequirementIdentity(found.Kind, found.Title, found.ExternalRef, found.FeatureNodeId, found.ParentRequirementId);
        var next = current with { Title = bodyChanged ? title : current.Title, ExternalRef = label ?? current.ExternalRef };
        var written = await WriteEditAsync(scope, found.Id, found.RowVersion, next, current, bodyChanged ? text : null, cancellationToken).ConfigureAwait(false);
        if (written.IsSuccess)
        {
            tally.MarkUpdated(found.Id);
        }

        return written;
    }

    private static string RequirementKindOf(TrackerItemKind kind) => kind == TrackerItemKind.Epic ? "epic" : "user_story";
}

/// <summary>The identity of an import: the tenant, the connection's project, the connection, the acting member and the selection.</summary>
/// <param name="OrgId">The open scope's organization.</param>
/// <param name="ProjectId">The connection's project: the only project requirements are written in.</param>
/// <param name="ConnectionId">The connection the issues are read through.</param>
/// <param name="MembershipId">The acting member, or null for a service principal.</param>
/// <param name="SelectionHash">The hash of the selection the issues were read with; every item written carries it.</param>
internal sealed record ImportScope(Guid OrgId, Guid ProjectId, Guid ConnectionId, Guid? MembershipId, string SelectionHash);
