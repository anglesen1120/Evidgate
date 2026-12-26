using System.Globalization;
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
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;
using Npgsql;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>
/// Handler of <see cref="AcceptGenerationCommand"/>: locks the generation row, checks the caller's <c>If-Match</c>
/// and the run's state, locks the named drafts in id order, then publishes them in one batch (an item becomes
/// <c>active</c>, a test case <c>approved</c>) and records what it published on the generation row.
/// </summary>
/// <remarks>
/// A failed <see cref="Result{T}"/> makes the transaction behaviour dispose the scope uncommitted, so every refusal
/// after the first lock rolls the whole accept back. A call whose references were all accepted already writes nothing
/// and suppresses its audit row.
/// </remarks>
[AuditedAction("authoring.generation.accept")]
[Permission(Permissions.Authoring.Write)]
internal sealed class AcceptGenerationCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    AuthoringVersionWriter writer,
    IAuditTrail audit)
    : ICommandHandler<AcceptGenerationCommand, Result<AcceptGenerationResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<AcceptGenerationResponse>> Handle(
        AcceptGenerationCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(AcceptGenerationCommand));
        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<AcceptGenerationResponse>(scopeError);
        }

        var (request, shapeError) = AcceptGenerationRequestReader.Read(command.Body);
        if (shapeError is not null || request is null)
        {
            return Result.Failure<AcceptGenerationResponse>(shapeError!);
        }

        var orgId = scopes.Require().OrgId;
        if (await AuthoringProjectProbe.MissingAsync(db, orgId, command.ProjectId, cancellationToken)
                .ConfigureAwait(false) is { } missingProject)
        {
            return Result.Failure<AcceptGenerationResponse>(missingProject);
        }

        var (row, lockError) = await LockGenerationAsync(orgId, command, cancellationToken).ConfigureAwait(false);
        if (lockError is not null || row is null)
        {
            return Result.Failure<AcceptGenerationResponse>(lockError!);
        }

        if (RowRefusal(row, command.ExpectedVersion) is { } refusal)
        {
            return Result.Failure<AcceptGenerationResponse>(refusal);
        }

        var output = AcceptGenerationRefs.ParseOutputRefs(row.OutputRefs);
        var accepted = AcceptGenerationRefs.ParseAcceptedRefs(row.AcceptedRefs);
        var (pending, planError) = Plan(request.Refs, output, accepted);
        if (planError is not null)
        {
            return Result.Failure<AcceptGenerationResponse>(planError);
        }

        return pending.Count == 0
            ? Unchanged(request.Refs, accepted)
            : await PublishAsync(orgId, command, request, row.Version, pending, accepted, row.InputRefs, cancellationToken)
                .ConfigureAwait(false);
    }

    // What the locked row alone decides: a text has no drafts at all, then the caller's version, then the state.
    private static Error? RowRefusal(AuthoringGenerationAcceptSql.AcceptRow row, int expectedVersion)
    {
        if (GenerationActionSpec.IsResultTextKind(row.Action))
        {
            return AcceptGenerationErrors.ResultText();
        }

        if (row.Version != expectedVersion)
        {
            return AuthoringRequestScope.Stale("generation", row.Version);
        }

        return string.Equals(row.State, "succeeded", StringComparison.Ordinal)
            ? null
            : AcceptGenerationErrors.NotSucceeded(row.State);
    }

    private async ValueTask<Result<AcceptGenerationResponse>> PublishAsync(
        Guid orgId,
        AcceptGenerationCommand command,
        AcceptGenerationRequest request,
        int generationVersion,
        List<PendingRef> pending,
        IReadOnlyList<GenerationAcceptedRef> accepted,
        string inputRefs,
        CancellationToken cancellationToken)
    {
        var (locked, lockDraftsError) = await LockDraftsAsync(orgId, command.ProjectId, pending, cancellationToken)
            .ConfigureAwait(false);
        if (lockDraftsError is not null)
        {
            return Result.Failure<AcceptGenerationResponse>(lockDraftsError);
        }

        if (CheckDrafts(pending, locked, generationVersion) is { } draftError)
        {
            return Result.Failure<AcceptGenerationResponse>(draftError);
        }

        var pins = GenerationRunStore.ParseInputRefs(inputRefs);
        if (pins.BugId is not null
            && await CheckParentsAsync(orgId, command.ProjectId, pending, cancellationToken).ConfigureAwait(false)
                is { } parentError)
        {
            return Result.Failure<AcceptGenerationResponse>(parentError);
        }

        var actor = await AuthoringRequestScope.ActorMembershipAsync(db, orgId, principals, cancellationToken)
            .ConfigureAwait(false);

        var (published, writeError) = await PublishDraftsAsync(
            orgId, command.ProjectId, pending, locked, request, actor, cancellationToken).ConfigureAwait(false);
        if (writeError is not null || published is null)
        {
            return Result.Failure<AcceptGenerationResponse>(writeError!);
        }

        var (tally, linkError) = await WriteLinksAsync(orgId, command.ProjectId, pins, pending, actor, cancellationToken)
            .ConfigureAwait(false);
        if (linkError is not null)
        {
            return Result.Failure<AcceptGenerationResponse>(linkError);
        }

        var merged = new List<GenerationAcceptedRef>(accepted.Count + published.Count);
        merged.AddRange(accepted);
        merged.AddRange(published);

        if (await RecordAsync(orgId, command, actor, merged, cancellationToken).ConfigureAwait(false) is { } recordError)
        {
            return Result.Failure<AcceptGenerationResponse>(recordError);
        }

        return Answer(command, request.Refs, accepted, published, pins, tally);
    }

    // One audit row per accept: how many drafts it published and, for a sourced run, how many links it wrote.
    private Result<AcceptGenerationResponse> Answer(
        AcceptGenerationCommand command,
        IReadOnlyList<AcceptGenerationRef> refs,
        IReadOnlyList<GenerationAcceptedRef> accepted,
        List<GenerationAcceptedRef> published,
        GenerationRunStore.InputRefs pins,
        AcceptGenerationLinks.LinkTally tally)
    {
        var linked = pins.RequirementVersionIds.Count > 0 || pins.BugId is not null;
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["count"] = published.Count.ToString(CultureInfo.InvariantCulture),
        };
        if (linked)
        {
            metadata["requirement_link_count"] = tally.Requirement.ToString(CultureInfo.InvariantCulture);
            metadata["bug_link_count"] = tally.Bug.ToString(CultureInfo.InvariantCulture);
        }

        audit.Describe(new AuditObject(
            "authoring_generation",
            command.GenerationId.ToString("D"),
            Metadata: metadata,
            ProjectId: command.ProjectId));

        return Result.Success(new AcceptGenerationResponse(
            ResponseRefs(refs, accepted, published),
            Changed: true,
            LinksWritten: linked ? tally.Requirement + tally.Bug : null,
            LinksSkipped: linked ? tally.Skipped : null));
    }

    // A concurrent hand-made link for the same pair can hold the insert past the lock timeout.
    private async Task<(AcceptGenerationLinks.LinkTally Tally, Error? Error)> WriteLinksAsync(
        Guid orgId,
        Guid projectId,
        GenerationRunStore.InputRefs pins,
        List<PendingRef> pending,
        Guid? actor,
        CancellationToken cancellationToken)
    {
        try
        {
            return (await AcceptGenerationLinks.WriteAsync(
                db,
                orgId,
                projectId,
                pins.RequirementVersionIds,
                pins.BugId,
                [.. pending.Select(entry => (entry.Ref.EntityId, entry.Produced.RequirementRefs))],
                actor,
                cancellationToken).ConfigureAwait(false), null);
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return (default, AuthoringErrors.Unavailable());
        }
    }

    private async ValueTask<(AuthoringGenerationAcceptSql.AcceptRow? Row, Error? Error)> LockGenerationAsync(
        Guid orgId,
        AcceptGenerationCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);
            var row = await db.QuerySingleOrDefaultAsync<AuthoringGenerationAcceptSql.AcceptRow>(
                AuthoringGenerationAcceptSql.Lock,
                new { org_id = orgId, project_id = command.ProjectId, id = command.GenerationId },
                cancellationToken).ConfigureAwait(false);

            return row is null ? (null, AcceptGenerationErrors.NotFound()) : (row, null);
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return (null, AuthoringErrors.Unavailable());
        }
    }

    /// <summary>A reference the generation produced that has not been accepted yet.</summary>
    private sealed record PendingRef(int Index, AcceptGenerationRef Ref, AcceptGenerationRefs.OutputRef Produced);

    // A bug run publishes cases under an approved item; a parent gone since the run refuses the whole accept.
    private async Task<Error?> CheckParentsAsync(
        Guid orgId,
        Guid projectId,
        List<PendingRef> pending,
        CancellationToken cancellationToken)
    {
        try
        {
            var inactive = await AcceptGenerationLinks.InactiveParentIndexAsync(
                db, orgId, projectId, [.. pending.Select(entry => entry.Ref.EntityId)], cancellationToken)
                .ConfigureAwait(false);
            return inactive is { } index ? ParentNotApproved(pending[index].Index) : null;
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return AuthoringErrors.Unavailable();
        }
    }

    // 409 invalid_transition: the parent item of a regression case is no longer approved.
    private static Error ParentNotApproved(int index) => Error.Conflict(
        ApiErrorCode.InvalidTransition,
        "a regression case's parent item is no longer active",
        [new ErrorDetail("/refs/" + index.ToString(CultureInfo.InvariantCulture) + "/entity_id", "checklist_item_not_approved")]);

    private static (List<PendingRef> Pending, Error? Error) Plan(
        IReadOnlyList<AcceptGenerationRef> refs,
        IReadOnlyList<AcceptGenerationRefs.OutputRef> output,
        IReadOnlyList<GenerationAcceptedRef> accepted)
    {
        var pending = new List<PendingRef>(refs.Count);
        for (var index = 0; index < refs.Count; index++)
        {
            var reference = refs[index];
            var produced = output.FirstOrDefault(entry =>
                string.Equals(entry.EntityKind, reference.EntityKind, StringComparison.Ordinal)
                && entry.EntityId == reference.EntityId);
            if (produced is null)
            {
                return ([], AcceptGenerationErrors.ForeignRef(index));
            }

            if (accepted.Any(entry =>
                    string.Equals(entry.EntityKind, reference.EntityKind, StringComparison.Ordinal)
                    && entry.EntityId == reference.EntityId))
            {
                continue;
            }

            pending.Add(new PendingRef(index, reference, produced));
        }

        return (pending, null);
    }

    private async ValueTask<(Dictionary<Guid, AcceptGenerationDrafts.LockedDraft> Drafts, Error? Error)> LockDraftsAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyList<PendingRef> pending,
        CancellationToken cancellationToken)
    {
        try
        {
            // The lock_timeout of the generation row lock still holds here. One generation makes drafts of one kind,
            // and every pending reference was matched against what it produced.
            var drafts = await AcceptGenerationDrafts.LockAsync(
                db,
                pending[0].Ref.EntityKind,
                orgId,
                projectId,
                pending.Select(entry => entry.Ref.EntityId).ToArray(),
                cancellationToken).ConfigureAwait(false);

            // A draft deleted after the run produced it is no longer a draft to publish.
            var gone = pending.OrderBy(entry => entry.Ref.EntityId)
                .FirstOrDefault(entry => !drafts.ContainsKey(entry.Ref.EntityId));

            return (drafts, gone is null ? null : AcceptGenerationErrors.DraftNotPublishable(gone.Index));
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return ([], AuthoringErrors.Unavailable());
        }
    }

    private static Error? CheckDrafts(
        IReadOnlyList<PendingRef> pending,
        Dictionary<Guid, AcceptGenerationDrafts.LockedDraft> locked,
        int generationVersion)
    {
        foreach (var entry in pending)
        {
            // Items and cases name the unreviewed state alike.
            if (!string.Equals(locked[entry.Ref.EntityId].State, ChecklistItemStateMachine.Draft, StringComparison.Ordinal))
            {
                return AcceptGenerationErrors.DraftNotPublishable(entry.Index);
            }
        }

        var stale = new List<(int Index, int CurrentVersion)>();
        foreach (var entry in pending)
        {
            var draft = locked[entry.Ref.EntityId];
            if (draft.Version != entry.Ref.VersionNo)
            {
                stale.Add((entry.Index, draft.Version));
            }
        }

        return stale.Count == 0 ? null : AcceptGenerationErrors.StaleDrafts(generationVersion, stale);
    }

    private async ValueTask<(List<GenerationAcceptedRef>? Published, Error? Error)> PublishDraftsAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyList<PendingRef> pending,
        Dictionary<Guid, AcceptGenerationDrafts.LockedDraft> locked,
        AcceptGenerationRequest request,
        Guid? actor,
        CancellationToken cancellationToken)
    {
        var changes = pending.Select(entry => locked[entry.Ref.EntityId].Publish).ToList();

        var context = request.Reason is null ? null : new AuthoringAppendContext { Reason = request.Reason };
        var appended = await writer.AppendAsync(
            orgId,
            projectId,
            Guid.CreateVersion7(),
            actor,
            changes,
            context,
            cancellationToken).ConfigureAwait(false);
        if (!appended.IsSuccess || appended.Value is not { } outcome)
        {
            return (null, appended.Error!);
        }

        if (outcome.Versions.Count != pending.Count || outcome.UnchangedEntityIds.Count > 0)
        {
            return (null, AuthoringErrors.InvalidTransition("a draft could not be published"));
        }

        var versions = outcome.Versions.ToDictionary(version => version.EntityId);
        var published = new List<GenerationAcceptedRef>(pending.Count);
        foreach (var entry in pending)
        {
            var version = versions[entry.Ref.EntityId];
            published.Add(new GenerationAcceptedRef(entry.Ref.EntityKind, entry.Ref.EntityId, version.VersionId, version.VersionNo));
        }

        return (published, null);
    }

    private async ValueTask<Error?> RecordAsync(
        Guid orgId,
        AcceptGenerationCommand command,
        Guid? actor,
        IReadOnlyList<GenerationAcceptedRef> merged,
        CancellationToken cancellationToken)
    {
        var updated = await db.ExecuteAsync(
            AuthoringGenerationAcceptSql.Record,
            new
            {
                org_id = orgId,
                project_id = command.ProjectId,
                id = command.GenerationId,
                accepted_by = actor,
                accepted_refs = AcceptGenerationRefs.Serialize(merged),
            },
            cancellationToken).ConfigureAwait(false);

        return updated == 1
            ? null
            : AuthoringErrors.InvalidTransition("the generation could not record the acceptance");
    }

    private Result<AcceptGenerationResponse> Unchanged(
        IReadOnlyList<AcceptGenerationRef> refs,
        IReadOnlyList<GenerationAcceptedRef> accepted)
    {
        audit.Suppress();

        return Result.Success(new AcceptGenerationResponse(
            ResponseRefs(refs, accepted, []),
            Changed: false));
    }

    private static List<GenerationAcceptedRef> ResponseRefs(
        IReadOnlyList<AcceptGenerationRef> refs,
        IReadOnlyList<GenerationAcceptedRef> accepted,
        IReadOnlyList<GenerationAcceptedRef> published)
    {
        var result = new List<GenerationAcceptedRef>(refs.Count);
        foreach (var reference in refs)
        {
            var match = published.Concat(accepted).FirstOrDefault(entry =>
                string.Equals(entry.EntityKind, reference.EntityKind, StringComparison.Ordinal)
                && entry.EntityId == reference.EntityId);
            if (match is not null)
            {
                result.Add(match);
            }
        }

        return result;
    }
}
