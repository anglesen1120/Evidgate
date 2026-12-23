using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

/// <summary>The inputs of a rebuild or translate: the named drafts or rows, and the identity of them.</summary>
internal sealed partial class GenerationSourceReader
{
    /// <summary>
    /// Reads the named rows in id order, refusing the whole request at the first one the action may not start from.
    /// </summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="request">The rows and what is asked of them.</param>
    /// <param name="requestedNodeId">A node every row must sit under, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<(GenerationSource? Source, Error? Error)> TargetsAsync(
        Guid orgId,
        Guid projectId,
        GenerationTargetRequest request,
        Guid? requestedNodeId,
        CancellationToken cancellationToken)
    {
        var isCase = request.Kind == AuthoringEntityKind.ManualTestCase;
        var rows = (await db.QueryAsync<AuthoringGenerationSourceSql.TargetRow>(
            isCase ? AuthoringGenerationSourceSql.TargetCases : AuthoringGenerationSourceSql.TargetItems,
            new { org_id = orgId, project_id = projectId, ids = request.Ids.ToArray() },
            cancellationToken).ConfigureAwait(false)).ToDictionary(row => row.Id);

        var list = isCase ? "/manual_case_ids" : "/checklist_item_ids";
        for (var index = 0; index < request.Ids.Count; index++)
        {
            var path = string.Create(CultureInfo.InvariantCulture, $"{list}/{index}");
            rows.TryGetValue(request.Ids[index], out var row);
            var refusal = string.Equals(request.Action, GenerationActionSpec.RebuildAction, StringComparison.Ordinal)
                ? RebuildRefusal(path, row, request)
                : TranslateRefusal(path, row, isCase);
            if (refusal is not null)
            {
                return (null, refusal);
            }

            var node = isCase ? row!.NodeId : row!.ParentId;
            if (requestedNodeId is { } requested && node != requested)
            {
                return Refused("/feature_node_id", "feature_node_mismatch", "every row must sit under the feature node");
            }
        }

        return (Source(request, [.. request.Ids.Order().Select(id => rows[id])]), null);
    }

    // A draft an AI wrote and nobody touched is replaceable; a person's edit needs their confirmation.
    private static Error? RebuildRefusal(
        string path,
        AuthoringGenerationSourceSql.TargetRow? row,
        GenerationTargetRequest request)
    {
        var draft = request.Kind == AuthoringEntityKind.ManualTestCase
            ? ManualTestCaseStateMachine.Draft
            : ChecklistItemStateMachine.Draft;
        if (row is null
            || !string.Equals(row.Source, AuthoringWireValues.SourceName(AuthoringSource.Ai), StringComparison.Ordinal)
            || !string.Equals(row.State, draft, StringComparison.Ordinal))
        {
            return GenerationErrors.Invalid(path, "not_a_draft", "only a live AI draft of this project can be rebuilt");
        }

        if (row.Version > 1 && !request.ConfirmEdited)
        {
            return GenerationErrors.Invalid(path, "draft_edited", "the draft was edited; confirm_edited replaces it");
        }

        if (row.HasCases)
        {
            return GenerationErrors.Invalid(path, "item_has_cases", "an item with test cases cannot be replaced");
        }

        return RetiredItem(path, row);
    }

    private static Error? TranslateRefusal(string path, AuthoringGenerationSourceSql.TargetRow? row, bool isCase)
    {
        if (row is not null)
        {
            return RetiredItem(path, row);
        }

        return isCase
            ? GenerationErrors.Invalid(path, "manual_case_not_found", "no live test case with that id is visible in this project")
            : GenerationErrors.Invalid(path, "checklist_item_not_found", "no live checklist item with that id is visible in this project");
    }

    // The writer takes no new case under a retired item, so the call would be paid for nothing.
    private static Error? RetiredItem(string path, AuthoringGenerationSourceSql.TargetRow row) =>
        string.Equals(row.ParentState, ChecklistItemStateMachine.Retired, StringComparison.Ordinal)
            ? GenerationErrors.Invalid(path, "checklist_item_retired", "a retired checklist item takes no new test cases")
            : null;

    private static GenerationSource Source(
        GenerationTargetRequest request,
        IReadOnlyList<AuthoringGenerationSourceSql.TargetRow> rows)
    {
        var isCase = request.Kind == AuthoringEntityKind.ManualTestCase;
        var isRebuild = string.Equals(request.Action, GenerationActionSpec.RebuildAction, StringComparison.Ordinal);
        var kind = AuthoringWireValues.EntityKindName(request.Kind);
        var records = new AuthoringLlmInput[rows.Count];
        var identity = new JsonArray();
        var codePoints = 0;
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var text = isCase ? CaseText(row, isRebuild) : TargetItemText(row, isRebuild);
            records[index] = new AuthoringLlmInput((isCase ? "manual_case:" : "checklist_item:") + Id(row.Id), text);
            var entry = new JsonObject { ["source_id"] = records[index].SourceId, ["text"] = text };
            if (isRebuild)
            {
                // Any change to a draft, an accept included, moves its version and so the identity.
                entry["version"] = row.Version;
            }

            identity.Add(entry);
            codePoints += GenerationEnvelopeBuilder.CountCodePoints(text);
        }

        var inputRefs = new JsonObject
        {
            ["target_kind"] = kind,
            ["target_ids"] = new JsonArray([.. rows.Select(row => (JsonNode?)Id(row.Id))]),
            ["items_hash"] = CanonicalHash.Compute(identity.ToJsonString()),
        };
        if (request.ConfirmEdited)
        {
            inputRefs["confirm_edited"] = true;
        }

        if (request.TargetLanguage is { } language)
        {
            inputRefs["target_language"] = language;
        }

        var json = inputRefs.ToJsonString();
        return new GenerationSource(
            [],
            json,
            CanonicalHash.Compute(json),
            records,
            request.TargetLanguage is { } target ? [new("target_language", target)] : [],
            codePoints,
            rows.Count,
            NodeId: null,
            isCase ? [.. rows.Select(row => row.ParentId).Distinct()] : [])
        {
            Targets = [.. rows.Select(row => new GenerationTarget(
                row.Id, row.ParentId, row.Priority, row.Position, row.Title, row.Description, row.Precondition, row.Steps,
                OwnText(row, isCase)))],
        };
    }

    // What the row itself holds, as it is sent: no id line and none of the context a rebuild adds around it.
    private static string OwnText(AuthoringGenerationSourceSql.TargetRow row, bool isCase)
    {
        if (!isCase)
        {
            return TargetItemText(row, isRebuild: false);
        }

        var text = CaseText(row, isRebuild: false);
        return text[(text.IndexOf('\n', StringComparison.Ordinal) + 1)..];
    }

    // A translation reads only what it must translate; a rebuild also gets the context to do better.
    private static string TargetItemText(AuthoringGenerationSourceSql.TargetRow row, bool isRebuild)
    {
        var text = new StringBuilder("title: ").Append(row.Title);
        Line(text, "description", row.Description);
        if (isRebuild)
        {
            Line(text, "priority", row.Priority);
            Line(text, "feature", row.ParentTitle);
        }

        return text.ToString();
    }

    private static string CaseText(AuthoringGenerationSourceSql.TargetRow row, bool isRebuild)
    {
        var text = new StringBuilder("checklist_item_id: ").Append(Id(row.ParentId));
        if (isRebuild)
        {
            Line(text, "checklist item", row.ParentTitle);
            Line(text, "priority", row.Priority);
        }

        Line(text, "title", row.Title);
        Line(text, "description", row.Description);
        Line(text, "precondition", row.Precondition);
        using var document = JsonDocument.Parse(row.Steps!);
        foreach (var step in document.RootElement.GetProperty("steps").EnumerateArray())
        {
            var no = step.GetProperty("no").GetRawText();
            foreach (var member in (ReadOnlySpan<string>)["action", "expected", "data"])
            {
                if (step.TryGetProperty(member, out var value))
                {
                    text.Append("\nstep ").Append(no).Append(' ').Append(member).Append(": ").Append(value.GetString());
                }
            }
        }

        return text.ToString();
    }

    private static void Line(StringBuilder text, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            text.Append('\n').Append(name).Append(": ").Append(value);
        }
    }
}
