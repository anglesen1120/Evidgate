using System.Globalization;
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

    private async Task<DraftWriteResult> WriteDraftsAsync(
        Guid orgId,
        Guid projectId,
        AuthoringGenerationSql.RunRow row,
        IReadOnlyList<ChecklistDraftItem> items,
        Guid callId,
        CancellationToken cancellationToken)
    {
        var nodeId = ParseInputRefs(row.InputRefs).NodeId;
        if (nodeId is null)
        {
            return new DraftWriteResult(false, "[]", "input_unavailable", false);
        }

        if (items.Count == 0)
        {
            return new DraftWriteResult(true, "[]", string.Empty, false);
        }

        var nextPosition = await db.ScalarAsync<int?>(
            AuthoringGenerationSql.NextItemPosition,
            new { org_id = orgId, project_id = projectId, node_id = nodeId.Value },
            cancellationToken).ConfigureAwait(false) ?? 0;

        var changes = new List<EntityChange>(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var content = ChecklistItemFields.Content(
                nodeId.Value,
                item.Title,
                item.Description,
                item.Priority,
                ChecklistItemStateMachine.Draft,
                nextPosition + index);
            changes.Add(EntityChange.Create(AuthoringEntityKind.ChecklistItem, Guid.CreateVersion7(), content));
        }

        var appended = await AppendAsync(orgId, projectId, row.RequestedBy, callId, changes, cancellationToken)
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
        if (outcome.Versions.Count != items.Count)
        {
            return new DraftWriteResult(false, "[]", "draft_write_failed", false);
        }

        return new DraftWriteResult(true, BuildOutputRefs(outcome.Versions, items), string.Empty, false);
    }

    private async Task<Result<AuthoringAppendOutcome>?> AppendAsync(
        Guid orgId,
        Guid projectId,
        Guid? actorMembershipId,
        Guid callId,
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
                new AuthoringAppendContext { Source = AuthoringSource.Ai, AiRunId = callId },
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

    private static string BuildOutputRefs(IReadOnlyList<AuthoringVersionRef> versions, IReadOnlyList<ChecklistDraftItem> items)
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
                ["priority_flagged"] = items[index].PriorityFlagged,
            });
        }

        return refs.ToJsonString();
    }
}
