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

    private const string RebuiltReason = "rebuilt";

    // A stored answer writes the same drafts as a paid one; only the context names no call.
    private async Task<DraftWriteResult> WriteDraftsAsync(
        Guid orgId,
        Guid projectId,
        AuthoringGenerationSql.RunRow row,
        GenerationOutput output,
        IReadOnlyList<GenerationTarget> targets,
        bool fromCache,
        CancellationToken cancellationToken)
    {
        if (output.Count == 0)
        {
            return new DraftWriteResult(true, "[]", string.Empty, false);
        }

        var (drafts, failure) = output.Cases.Count > 0
            ? await CaseDraftsAsync(orgId, projectId, output.Cases, cancellationToken).ConfigureAwait(false)
            : await ItemDraftsAsync(orgId, projectId, row, output.Items, targets, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var pins = ParseInputRefs(row.InputRefs).RequirementVersionIds.Count;
        var (changes, links) = Changes(row.Action, output, drafts, targets, pins);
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

        return new DraftWriteResult(true, BuildOutputRefs(outcome.Versions, links), string.Empty, false);
    }

    private sealed record Draft(EntityChange Create, bool PriorityFlagged);

    private sealed record DraftLink(
        bool PriorityFlagged,
        string? Member,
        Guid? SourceId,
        IReadOnlyList<string>? RequirementRefs = null,
        int DroppedRequirementRefs = 0);

    // A rebuild removes each draft it replaces in the same batch, so one live draft per target remains.
    private static (List<EntityChange> Changes, Dictionary<Guid, DraftLink> Links) Changes(
        string action,
        GenerationOutput output,
        IReadOnlyList<Draft> drafts,
        IReadOnlyList<GenerationTarget> targets,
        int pins)
    {
        var rebuild = string.Equals(action, GenerationActionSpec.RebuildAction, StringComparison.Ordinal);
        var kind = output.Cases.Count > 0 ? AuthoringEntityKind.ManualTestCase : AuthoringEntityKind.ChecklistItem;
        var member = rebuild ? "replaces_entity_id" : "source_entity_id";
        var changes = new List<EntityChange>(drafts.Count * (rebuild ? 2 : 1));
        var links = new Dictionary<Guid, DraftLink>(drafts.Count);
        for (var index = 0; index < drafts.Count; index++)
        {
            var target = targets.Count == 0 ? (Guid?)null : targets[index].Id;
            if (rebuild)
            {
                changes.Add(EntityChange.SoftDelete(kind, target!.Value, RebuiltReason));
            }

            changes.Add(drafts[index].Create);
            var refs = pins > 0 && index < output.Items.Count ? output.Items[index].SplitRefs(pins) : default;
            links[drafts[index].Create.EntityId] = new DraftLink(
                drafts[index].PriorityFlagged,
                target is null ? null : member,
                target,
                refs.Kept,
                refs.Dropped);
        }

        return (changes, links);
    }

    // A replacement keeps its draft's place; every other new item goes to the end of its node.
    private async Task<(List<Draft> Drafts, DraftWriteResult? Failure)> ItemDraftsAsync(
        Guid orgId,
        Guid projectId,
        AuthoringGenerationSql.RunRow row,
        IReadOnlyList<ChecklistDraftItem> items,
        IReadOnlyList<GenerationTarget> targets,
        CancellationToken cancellationToken)
    {
        var node = ParseInputRefs(row.InputRefs).NodeId;
        if (node is null && targets.Count != items.Count)
        {
            return ([], new DraftWriteResult(false, "[]", "input_unavailable", false));
        }

        var rebuild = string.Equals(row.Action, GenerationActionSpec.RebuildAction, StringComparison.Ordinal);
        var next = new Dictionary<Guid, int>();
        var drafts = new List<Draft>(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var nodeId = node ?? targets[index].ParentId;
            var position = rebuild ? targets[index].Position : 0;
            if (!rebuild)
            {
                if (!next.TryGetValue(nodeId, out position))
                {
                    position = await db.ScalarAsync<int?>(
                        AuthoringGenerationSql.NextItemPosition,
                        new { org_id = orgId, project_id = projectId, node_id = nodeId },
                        cancellationToken).ConfigureAwait(false) ?? 0;
                }

                next[nodeId] = position + 1;
            }

            var content = ChecklistItemFields.Content(
                nodeId, item.Title, item.Description, item.Priority, ChecklistItemStateMachine.Draft, position);
            drafts.Add(new Draft(
                EntityChange.Create(AuthoringEntityKind.ChecklistItem, Guid.CreateVersion7(), content),
                item.PriorityFlagged));
        }

        return (drafts, null);
    }

    // Always new cases with new codes. The writer refuses an item retired or deleted since the claim.
    private async Task<(List<Draft> Drafts, DraftWriteResult? Failure)> CaseDraftsAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyList<TestCaseDraftItem> cases,
        CancellationToken cancellationToken)
    {
        if (cases.Count > AuthoringCodeAllocator.MaximumBatchSize)
        {
            return ([], new DraftWriteResult(false, "[]", "draft_write_failed", false));
        }

        var codes = await allocator.AllocateManyAsync(orgId, projectId, cases.Count, cancellationToken).ConfigureAwait(false);
        if (!codes.IsSuccess || codes.Value is null)
        {
            return ([], WriterFailure(codes.Error));
        }

        var drafts = new List<Draft>(cases.Count);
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
            drafts.Add(new Draft(
                EntityChange.Create(AuthoringEntityKind.ManualTestCase, Guid.CreateVersion7(), content),
                draft.PriorityFlagged));
        }

        return (drafts, null);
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

    // A new draft of either kind is stored in the state named "draft". A removed draft is not an output.
    private static string BuildOutputRefs(IReadOnlyList<AuthoringVersionRef> versions, Dictionary<Guid, DraftLink> links)
    {
        var refs = new JsonArray();
        foreach (var version in versions)
        {
            if (!links.TryGetValue(version.EntityId, out var link))
            {
                continue;
            }

            var entry = new JsonObject
            {
                ["entity_kind"] = AuthoringWireValues.EntityKindName(version.EntityKind),
                ["entity_id"] = version.EntityId.ToString("D", CultureInfo.InvariantCulture),
                ["version_id"] = version.VersionId.ToString("D", CultureInfo.InvariantCulture),
                ["version_no"] = version.VersionNo,
                ["state"] = ChecklistItemStateMachine.Draft,
                ["priority_flagged"] = link.PriorityFlagged,
            };
            if (link.Member is not null)
            {
                entry[link.Member] = link.SourceId!.Value.ToString("D", CultureInfo.InvariantCulture);
            }

            // Runs without pins write neither member, so their stored refs are unchanged.
            if (link.RequirementRefs is not null)
            {
                var named = new JsonArray();
                foreach (var label in link.RequirementRefs)
                {
                    named.Add(label);
                }

                entry["requirement_refs"] = named;
                entry["dropped_requirement_refs"] = link.DroppedRequirementRefs;
            }

            refs.Add(entry);
        }

        return refs.ToJsonString();
    }
}
