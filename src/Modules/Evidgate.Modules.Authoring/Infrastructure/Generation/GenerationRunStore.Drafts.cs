using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

internal sealed partial class GenerationRunStore
{
    private sealed record DraftWriteResult(bool Ok, string OutputRefsJson, string FailureCode, bool Retryable);

    // A stored answer writes the same drafts as a paid one; only the context names no call.
    private async Task<DraftWriteResult> WriteDraftsAsync(
        Guid orgId,
        Guid projectId,
        AuthoringGenerationSql.RunRow row,
        GenerationOutput output,
        bool fromCache,
        CancellationToken cancellationToken)
    {
        if (output.Count == 0)
        {
            return new DraftWriteResult(true, "[]", string.Empty, false);
        }

        var (changes, flags, failure) = output.Cases.Count > 0
            ? await CaseChangesAsync(orgId, projectId, output.Cases, cancellationToken).ConfigureAwait(false)
            : await ItemChangesAsync(orgId, projectId, row, output.Items, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var context = fromCache
            ? new AuthoringAppendContext { Source = AuthoringSource.Ai, CacheHitGenerationId = row.Id }
            : new AuthoringAppendContext { Source = AuthoringSource.Ai, AiRunId = row.Id };
        var appended = await AppendAsync(orgId, projectId, row.RequestedBy, context, changes, cancellationToken)
            .ConfigureAwait(false);
        if (appended is null)
        {
            return new DraftWriteResult(false, "[]", "unavailable", true);
        }

        if (!appended.IsSuccess || appended.Value is null)
        {
            return WriterFailure(appended.Error);
        }

        var outcome = appended.Value;
        if (outcome.Versions.Count != changes.Count)
        {
            return new DraftWriteResult(false, "[]", "draft_write_failed", false);
        }

        return new DraftWriteResult(true, BuildOutputRefs(outcome.Versions, flags), string.Empty, false);
    }

    private async Task<(List<EntityChange> Changes, List<bool> Flags, DraftWriteResult? Failure)> ItemChangesAsync(
        Guid orgId,
        Guid projectId,
        AuthoringGenerationSql.RunRow row,
        IReadOnlyList<ChecklistDraftItem> items,
        CancellationToken cancellationToken)
    {
        if (ParseInputRefs(row.InputRefs).NodeId is not { } nodeId)
        {
            return ([], [], new DraftWriteResult(false, "[]", "input_unavailable", false));
        }

        var nextPosition = await db.ScalarAsync<int?>(
            AuthoringGenerationSql.NextItemPosition,
            new { org_id = orgId, project_id = projectId, node_id = nodeId },
            cancellationToken).ConfigureAwait(false) ?? 0;

        var changes = new List<EntityChange>(items.Count);
        var flags = new List<bool>(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var content = ChecklistItemFields.Content(
                nodeId,
                item.Title,
                item.Description,
                item.Priority,
                ChecklistItemStateMachine.Draft,
                nextPosition + index);
            changes.Add(EntityChange.Create(AuthoringEntityKind.ChecklistItem, Guid.CreateVersion7(), content));
            flags.Add(item.PriorityFlagged);
        }

        return (changes, flags, null);
    }

    // Always new drafts: an existing case is never touched. The writer refuses an item retired or deleted since the claim.
    private async Task<(List<EntityChange> Changes, List<bool> Flags, DraftWriteResult? Failure)> CaseChangesAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyList<TestCaseDraftItem> cases,
        CancellationToken cancellationToken)
    {
        if (cases.Count > AuthoringCodeAllocator.MaximumBatchSize)
        {
            return ([], [], new DraftWriteResult(false, "[]", "draft_write_failed", false));
        }

        var codes = await allocator.AllocateManyAsync(orgId, projectId, cases.Count, cancellationToken).ConfigureAwait(false);
        if (!codes.IsSuccess || codes.Value is null)
        {
            return ([], [], WriterFailure(codes.Error));
        }

        var changes = new List<EntityChange>(cases.Count);
        var flags = new List<bool>(cases.Count);
        for (var index = 0; index < cases.Count; index++)
        {
            var draft = cases[index];
            var content = JsonSerializer.SerializeToElement(AuthoringContent.ManualTestCase(
                draft.ChecklistItemId,
                codes.Value[index].Value,
                draft.Title,
                draft.Description,
                draft.Precondition,
                JsonNode.Parse(draft.StepsJson),
                draft.Priority,
                ManualTestCaseStateMachine.NewCaseState));
            changes.Add(EntityChange.Create(AuthoringEntityKind.ManualTestCase, Guid.CreateVersion7(), content));
            flags.Add(draft.PriorityFlagged);
        }

        return (changes, flags, null);
    }

    private async Task<Result<AuthoringAppendOutcome>?> AppendAsync(
        Guid orgId,
        Guid projectId,
        Guid? actorMembershipId,
        AuthoringAppendContext context,
        IReadOnlyList<EntityChange> changes,
        CancellationToken cancellationToken)
    {
        try
        {
            return await writer.AppendAsync(
                orgId,
                projectId,
                Guid.CreateVersion7(),
                actorMembershipId,
                changes,
                context,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Npgsql.PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Npgsql.PostgresException)
        {
            return Result.Failure<AuthoringAppendOutcome>(
                AuthoringErrors.Invalid("/batch", "draft_write_failed", "the draft batch could not be written"));
        }
        catch (InvalidOperationException)
        {
            return Result.Failure<AuthoringAppendOutcome>(
                AuthoringErrors.Invalid("/batch", "draft_write_failed", "the draft batch could not be written"));
        }
    }

    private static DraftWriteResult WriterFailure(Evidgate.BuildingBlocks.SharedKernel.Results.Error? error)
    {
        var retryable = error?.Retryable == true;
        return new DraftWriteResult(false, "[]", retryable ? "unavailable" : "draft_write_failed", retryable);
    }

    // A new draft of either kind is stored in the state named "draft".
    private static string BuildOutputRefs(IReadOnlyList<AuthoringVersionRef> versions, List<bool> flags)
    {
        var refs = new JsonArray();
        for (var index = 0; index < versions.Count; index++)
        {
            var version = versions[index];
            refs.Add(new JsonObject
            {
                ["entity_kind"] = AuthoringWireValues.EntityKindName(version.EntityKind),
                ["entity_id"] = version.EntityId.ToString("D", CultureInfo.InvariantCulture),
                ["version_id"] = version.VersionId.ToString("D", CultureInfo.InvariantCulture),
                ["version_no"] = version.VersionNo,
                ["state"] = ChecklistItemStateMachine.Draft,
                ["priority_flagged"] = flags[index],
            });
        }

        return refs.ToJsonString();
    }
}
