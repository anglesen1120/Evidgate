using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

internal sealed partial class GenerationSourceReader
{
    /// <summary>A regression-case run over one live tracker bug and one active checklist item.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="bugId">The tracker item of kind bug.</param>
    /// <param name="itemId">The active parent checklist item.</param>
    /// <param name="requestedNodeId">The node the caller named, which the item must sit under, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<(GenerationSource? Source, Error? Error)> BugAsync(
        Guid orgId,
        Guid projectId,
        Guid bugId,
        Guid itemId,
        Guid? requestedNodeId,
        CancellationToken cancellationToken)
    {
        var bug = await db.QuerySingleOrDefaultAsync<AuthoringGenerationSourceSql.BugRow>(
            AuthoringGenerationSourceSql.Bug,
            new { org_id = orgId, project_id = projectId, id = bugId },
            cancellationToken).ConfigureAwait(false);
        if (bug is null)
        {
            return Refused("/bug_id", "bug_not_found", BugNotFoundMessage);
        }

        if (string.IsNullOrWhiteSpace(bug.Title))
        {
            return Refused("/bug_id", "input_state_invalid", "the bug has no title");
        }

        var (items, itemError) = await TestCasesAsync(
            orgId, projectId, [itemId], requestedNodeId, cancellationToken, requireActive: true).ConfigureAwait(false);
        if (items is null)
        {
            return (null, itemError);
        }

        var bugText = "title: " + bug.Title + "\nkey: " + bug.ProviderKey;
        var bugRecord = new AuthoringLlmInput("bug", bugText);
        var records = new List<AuthoringLlmInput>(items.Records.Count + 1) { bugRecord };
        records.AddRange(items.Records);

        var itemIdentity = new JsonArray();
        foreach (var record in items.Records)
        {
            itemIdentity.Add(new JsonObject { ["source_id"] = record.SourceId, ["text"] = record.Text });
        }

        var bugHash = CanonicalHash.Compute(
            new JsonObject { ["source_id"] = bugRecord.SourceId, ["text"] = bugRecord.Text }.ToJsonString());
        var inputRefs = new JsonObject
        {
            ["checklist_item_ids"] = new JsonArray([.. items.ChecklistItemIds.Select(id => (JsonNode?)Id(id))]),
            ["items_hash"] = CanonicalHash.Compute(itemIdentity.ToJsonString()),
            ["bug_id"] = Id(bugId),
            ["bug_hash"] = bugHash,
        }.ToJsonString();

        return (new GenerationSource(
            [],
            inputRefs,
            CanonicalHash.Compute(inputRefs),
            records,
            [],
            items.InputCodePoints + GenerationEnvelopeBuilder.CountCodePoints(bugText),
            items.ScopeItems,
            NodeId: null,
            items.ChecklistItemIds)
        { BugId = bugId }, null);
    }
}
