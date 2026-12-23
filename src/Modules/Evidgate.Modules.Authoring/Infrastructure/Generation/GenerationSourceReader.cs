using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Application.Intake;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

/// <summary>
/// Reads what a generation run sends and the identity of it. The request, the estimate and the run all read through
/// here, so a run sends what was quoted or fails as <c>input_unavailable</c>.
/// </summary>
internal sealed partial class GenerationSourceReader(ITenantDb db)
{
    private const string ImageKind = "image";
    private const string ReadyState = "ready";

    /// <summary>The one closed answer for a requirement that is missing, foreign, deleted or unreadable to the caller.</summary>
    internal const string RequirementNotFoundMessage = "no live requirement with that id is visible in this project";

    /// <summary>The one closed answer for a bug that is missing, foreign, removed, not a bug or unreadable to the caller.</summary>
    internal const string BugNotFoundMessage = "no live bug with that id is visible in this project";

    /// <summary>The requirement text of one ready intake and the node its checklist goes under.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="intakeId">The intake.</param>
    /// <param name="requestedNodeId">The node the caller named, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<(GenerationSource? Source, Error? Error)> ChecklistAsync(
        Guid orgId,
        Guid projectId,
        Guid intakeId,
        Guid? requestedNodeId,
        CancellationToken cancellationToken)
    {
        var (row, intakeError) = await ReadIntakeAsync(orgId, projectId, intakeId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return (null, intakeError);
        }

        var (nodeId, nodeTitle, nodeError) = await ResolveNodeAsync(
            orgId, projectId, row.FeatureNodeId, requestedNodeId, cancellationToken).ConfigureAwait(false);
        if (nodeError is not null)
        {
            return (null, nodeError);
        }

        var inputRefs = new JsonObject
        {
            ["feature_node_id"] = Id(nodeId),
            ["intake_id"] = Id(intakeId),
            ["node_title_hash"] = CanonicalHash.Compute(JsonValue.Create(nodeTitle).ToJsonString()),
            ["text_hash"] = row.TextHash,
        }.ToJsonString();

        return (new GenerationSource(
            [intakeId],
            inputRefs,
            CanonicalHash.Compute(inputRefs),
            [new("intake:" + Id(intakeId), row.Text!)],
            [new("target_node_title", nodeTitle)],
            GenerationEnvelopeBuilder.CountCodePoints(row.Text!),
            ScopeItems: 1,
            nodeId,
            []), null);
    }

    // The intake rules of a checklist run; null with no error when the run names no intake.
    private async Task<(AuthoringGenerationSql.StartIntakeRow? Row, Error? Error)> ReadIntakeAsync(
        Guid orgId,
        Guid projectId,
        Guid? intakeId,
        CancellationToken cancellationToken)
    {
        if (intakeId is not { } id)
        {
            return (null, null);
        }

        var row = await db.QuerySingleOrDefaultAsync<AuthoringGenerationSql.StartIntakeRow>(
            AuthoringGenerationSql.IntakeForStart,
            new { org_id = orgId, project_id = projectId, id },
            cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            return (null, GenerationErrors.Invalid("/intake_id", "input_not_found", "no intake with that id is visible in this project"));
        }

        if (string.Equals(row.Kind, ImageKind, StringComparison.Ordinal))
        {
            return (null, GenerationErrors.Invalid("/intake_id", "image_input_not_supported", "an image intake cannot be generated from"));
        }

        if (!string.Equals(row.State, ReadyState, StringComparison.Ordinal)
            || string.IsNullOrEmpty(row.Text)
            || row.TextHash is null
            || !string.Equals(IntakeText.Hash(row.Text), row.TextHash, StringComparison.Ordinal))
        {
            return (null, GenerationErrors.Invalid("/intake_id", "input_state_invalid", "the intake has no extracted text yet"));
        }

        return (row, null);
    }

    // The node a checklist run writes under: the intake's own node when it has one, else the requested node.
    private async Task<(Guid NodeId, string Title, Error? Error)> ResolveNodeAsync(
        Guid orgId,
        Guid projectId,
        Guid? intakeNodeId,
        Guid? requestedNodeId,
        CancellationToken cancellationToken)
    {
        if (requestedNodeId is { } requested && intakeNodeId is { } intakeNode && requested != intakeNode)
        {
            return (default, string.Empty, GenerationErrors.Invalid(
                "/feature_node_id", "feature_node_mismatch", "the feature node must equal the intake's"));
        }

        if ((intakeNodeId ?? requestedNodeId) is not { } nodeId)
        {
            return (default, string.Empty, GenerationErrors.Invalid(
                "/feature_node_id", "required", "a feature node is required"));
        }

        var live = await db.QuerySingleOrDefaultAsync<AuthoringGenerationSql.LiveNodeRow>(
            AuthoringGenerationSql.LiveNode,
            new { org_id = orgId, project_id = projectId, id = nodeId },
            cancellationToken).ConfigureAwait(false);
        if (live is null)
        {
            return (default, string.Empty, GenerationErrors.Invalid(
                "/feature_node_id", "feature_node_not_found", "no live feature node with that id is visible in this project"));
        }

        // Refused here: the writer would refuse the drafts only after the call is paid for.
        if (!FeatureNodeKinds.ItemParentKinds.Contains(live.Kind, StringComparer.Ordinal))
        {
            return (default, string.Empty, GenerationErrors.Invalid(
                "/feature_node_id", "parent_kind_invalid", "checklist items attach to a category or sub-category node"));
        }

        return (nodeId, live.Title, null);
    }

    /// <summary>The checklist items test cases are asked for, in id order.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="itemIds">The distinct item ids.</param>
    /// <param name="requestedNodeId">A node every item must sit under, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<(GenerationSource? Source, Error? Error)> TestCasesAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyList<Guid> itemIds,
        Guid? requestedNodeId,
        CancellationToken cancellationToken,
        bool requireActive = false)
    {
        var rows = (await db.QueryAsync<AuthoringGenerationSourceSql.ItemRow>(
            AuthoringGenerationSourceSql.Items,
            new { org_id = orgId, project_id = projectId, ids = itemIds.ToArray() },
            cancellationToken).ConfigureAwait(false)).ToDictionary(row => row.Id);

        for (var index = 0; index < itemIds.Count; index++)
        {
            var path = string.Create(CultureInfo.InvariantCulture, $"/checklist_item_ids/{index}");
            if (!rows.TryGetValue(itemIds[index], out var row))
            {
                return Refused(path, "checklist_item_not_found", "no live checklist item with that id is visible in this project");
            }

            if (requireActive && !string.Equals(row.State, ChecklistItemStateMachine.Active, StringComparison.Ordinal))
            {
                return Refused(path, "checklist_item_not_approved", "a bug run needs an active checklist item");
            }

            if (string.Equals(row.State, ChecklistItemStateMachine.Retired, StringComparison.Ordinal))
            {
                return Refused(path, "checklist_item_retired", "a retired checklist item takes no new test cases");
            }

            if (requestedNodeId is { } node && row.NodeId != node)
            {
                return Refused("/feature_node_id", "feature_node_mismatch", "every checklist item must sit under the feature node");
            }
        }

        var ordered = itemIds.Order().ToArray();
        var records = new AuthoringLlmInput[ordered.Length];
        var identity = new JsonArray();
        var codePoints = 0;
        for (var index = 0; index < ordered.Length; index++)
        {
            var record = new AuthoringLlmInput("checklist_item:" + Id(ordered[index]), ItemText(rows[ordered[index]]));
            records[index] = record;
            identity.Add(new JsonObject { ["source_id"] = record.SourceId, ["text"] = record.Text });
            codePoints += GenerationEnvelopeBuilder.CountCodePoints(record.Text);
        }

        var inputRefs = new JsonObject
        {
            ["checklist_item_ids"] = new JsonArray([.. ordered.Select(id => (JsonNode?)Id(id))]),
            ["items_hash"] = CanonicalHash.Compute(identity.ToJsonString()),
        }.ToJsonString();

        return (new GenerationSource(
            [],
            inputRefs,
            CanonicalHash.Compute(inputRefs),
            records,
            [],
            codePoints,
            ordered.Length,
            NodeId: null,
            ordered), null);
    }

    private static string ItemText(AuthoringGenerationSourceSql.ItemRow row)
    {
        var text = new StringBuilder("title: ").Append(row.Title);
        if (!string.IsNullOrEmpty(row.Description))
        {
            text.Append("\ndescription: ").Append(row.Description);
        }

        return text.Append("\npriority: ").Append(row.Priority).Append("\nfeature: ").Append(row.NodeTitle).ToString();
    }

    private static string Id(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private static (GenerationSource? Source, Error? Error) Refused(string path, string reason, string message) =>
        (null, GenerationErrors.Invalid(path, reason, message));
}
