using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;
using Npgsql;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>
/// Handler of <see cref="AcceptGenerationCommand"/>: locks the generation row, checks the caller's <c>If-Match</c>
/// and the run's state, locks the named drafts in id order, then publishes them <c>draft → active</c> in one batch and
/// records what it published on the generation row.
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

        if (row.Version != command.ExpectedVersion)
        {
            return Result.Failure<AcceptGenerationResponse>(AuthoringRequestScope.Stale("generation", row.Version));
        }

        if (!string.Equals(row.State, "succeeded", StringComparison.Ordinal))
        {
            return Result.Failure<AcceptGenerationResponse>(AcceptGenerationErrors.NotSucceeded(row.State));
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
            : await PublishAsync(orgId, command, request, row.Version, pending, accepted, cancellationToken)
                .ConfigureAwait(false);
    }

    private async ValueTask<Result<AcceptGenerationResponse>> PublishAsync(
        Guid orgId,
        AcceptGenerationCommand command,
        AcceptGenerationRequest request,
        int generationVersion,
        List<PendingRef> pending,
        IReadOnlyList<GenerationAcceptedRef> accepted,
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

        var actor = await AuthoringRequestScope.ActorMembershipAsync(db, orgId, principals, cancellationToken)
            .ConfigureAwait(false);

        var (published, writeError) = await PublishDraftsAsync(
            orgId, command.ProjectId, pending, locked, request, actor, cancellationToken).ConfigureAwait(false);
        if (writeError is not null || published is null)
        {
            return Result.Failure<AcceptGenerationResponse>(writeError!);
        }

        var merged = new List<GenerationAcceptedRef>(accepted.Count + published.Count);
        merged.AddRange(accepted);
        merged.AddRange(published);

        if (await RecordAsync(orgId, command, actor, merged, cancellationToken).ConfigureAwait(false) is { } recordError)
        {
            return Result.Failure<AcceptGenerationResponse>(recordError);
        }

        audit.Describe(new AuditObject(
            "authoring_generation",
            command.GenerationId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["count"] = published.Count.ToString(CultureInfo.InvariantCulture),
            },
            ProjectId: command.ProjectId));

        return Result.Success(new AcceptGenerationResponse(
            ResponseRefs(request.Refs, accepted, published),
            Changed: true));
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
    private sealed record PendingRef(int Index, AcceptGenerationRef Ref);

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

            pending.Add(new PendingRef(index, reference));
        }

        return (pending, null);
    }

    private async ValueTask<(Dictionary<Guid, ChecklistItemDto> Items, Error? Error)> LockDraftsAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyList<PendingRef> pending,
        CancellationToken cancellationToken)
    {
        var parameters = new
        {
            org_id = orgId,
            project_id = projectId,
            ids = pending.Select(entry => entry.Ref.EntityId).ToArray(),
        };
        try
        {
            // The lock_timeout of the generation row lock still holds for both.
            await db.QueryAsync<Guid>(AuthoringGenerationAcceptSql.LockDraftParents, parameters, cancellationToken)
                .ConfigureAwait(false);
            var rows = await db
                .QueryAsync<ChecklistItemDto>(AuthoringGenerationAcceptSql.LockDrafts, parameters, cancellationToken)
                .ConfigureAwait(false);
            var items = rows.ToDictionary(row => row.ItemId);

            // A draft deleted after the run produced it is no longer a draft to publish.
            var gone = pending.OrderBy(entry => entry.Ref.EntityId)
                .FirstOrDefault(entry => !items.ContainsKey(entry.Ref.EntityId));

            return (items, gone is null ? null : AcceptGenerationErrors.DraftNotPublishable(gone.Index));
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return ([], AuthoringErrors.Unavailable());
        }
    }

    private static Error? CheckDrafts(
        IReadOnlyList<PendingRef> pending,
        Dictionary<Guid, ChecklistItemDto> locked,
        int generationVersion)
    {
        foreach (var entry in pending)
        {
            var item = locked[entry.Ref.EntityId];
            if (!string.Equals(item.State, ChecklistItemStateMachine.Draft, StringComparison.Ordinal))
            {
                return AcceptGenerationErrors.DraftNotPublishable(entry.Index);
            }
        }

        var stale = new List<(int Index, int CurrentVersion)>();
        foreach (var entry in pending)
        {
            var item = locked[entry.Ref.EntityId];
            if (item.Version != entry.Ref.VersionNo)
            {
                stale.Add((entry.Index, item.Version));
            }
        }

        return stale.Count == 0 ? null : AcceptGenerationErrors.StaleDrafts(generationVersion, stale);
    }

    private async ValueTask<(List<GenerationAcceptedRef>? Published, Error? Error)> PublishDraftsAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyList<PendingRef> pending,
        Dictionary<Guid, ChecklistItemDto> locked,
        AcceptGenerationRequest request,
        Guid? actor,
        CancellationToken cancellationToken)
    {
        var changes = new List<EntityChange>(pending.Count);
        foreach (var entry in pending)
        {
            var item = locked[entry.Ref.EntityId];
            changes.Add(EntityChange.Update(
                AuthoringEntityKind.ChecklistItem,
                item.ItemId,
                ChecklistItemFields.Content(item with { State = ChecklistItemStateMachine.Active })));
        }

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
