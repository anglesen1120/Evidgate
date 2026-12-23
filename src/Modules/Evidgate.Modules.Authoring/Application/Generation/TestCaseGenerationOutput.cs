using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>One manual test case a model proposed, in the form the server stores.</summary>
/// <param name="ChecklistItemId">The requested item the case sits under.</param>
/// <param name="Title">The case title, in NFC.</param>
/// <param name="Description">The description in NFC, when the model sent one.</param>
/// <param name="Precondition">The precondition in NFC, when the model sent one.</param>
/// <param name="StepsJson">The <c>{"steps":[…]}</c> document.</param>
/// <param name="Priority">The stored priority, after <see cref="GenerationPriority.Map"/>.</param>
/// <param name="PriorityFlagged">True when the model's priority claim was not backed by the case text.</param>
internal sealed record TestCaseDraftItem(
    Guid ChecklistItemId,
    string Title,
    string? Description,
    string? Precondition,
    string StepsJson,
    string Priority,
    bool PriorityFlagged);

/// <summary>Parses the only output a test-case generation accepts from a model.</summary>
internal static class TestCaseGenerationOutput
{
    /// <summary>The schema key of <c>contracts/schemas/authoring-generation-test-cases.v1.json</c>.</summary>
    internal const string SchemaKey = "authoring-generation-test-cases.v1";

    /// <summary>The schema of translated cases: the stored text bounds, since they carry stored text.</summary>
    internal const string TranslationSchemaKey = "authoring-generation-test-cases-translation.v1";

    /// <summary>
    /// Validates the model output, composes the text fields to NFC and maps each priority claim. The answer is taken
    /// whole or not at all: every case names a requested item, and every requested item has a case.
    /// </summary>
    /// <param name="schemas">The compiled contract schemas.</param>
    /// <param name="content">The raw model output.</param>
    /// <param name="requested">The items the run asked about.</param>
    /// <param name="criteria">The project's priority criteria.</param>
    /// <param name="translation">
    /// True for a translation: its own schema, and a step action may be empty, as a stored one may be.
    /// </param>
    /// <returns>
    /// The cases, or <c>null</c> when the content is refused. Never throws on model output and never echoes content.
    /// </returns>
    public static IReadOnlyList<TestCaseDraftItem>? Parse(
        ContractSchemaSet schemas,
        string? content,
        IReadOnlyList<Guid> requested,
        AiSettingsPriorityCriteria criteria,
        bool translation = false)
    {
        ArgumentNullException.ThrowIfNull(schemas);
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(criteria);

        var schemaKey = translation ? TranslationSchemaKey : SchemaKey;
        if (string.IsNullOrWhiteSpace(content) || !schemas.Contains(schemaKey))
        {
            return null;
        }

        if (!schemas.Validate(schemaKey, Encoding.UTF8.GetBytes(content)).IsValid)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(content);
            var cases = document.RootElement.GetProperty("cases");
            var uncovered = new HashSet<Guid>(requested);
            var parsed = new List<TestCaseDraftItem>(cases.GetArrayLength());
            foreach (var entry in cases.EnumerateArray())
            {
                if (ParseCase(schemas, entry, requested, criteria, translation) is not { } draft)
                {
                    return null;
                }

                uncovered.Remove(draft.ChecklistItemId);
                parsed.Add(draft);
            }

            return uncovered.Count == 0 ? parsed : null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            // A lone surrogate in a string surfaces as one of these while it is read or composed.
            return null;
        }
    }

    private static TestCaseDraftItem? ParseCase(
        ContractSchemaSet schemas,
        JsonElement entry,
        IReadOnlyList<Guid> requested,
        AiSettingsPriorityCriteria criteria,
        bool translation)
    {
        if (!Guid.TryParseExact(entry.GetProperty("checklist_item_id").GetString(), "D", out var itemId)
            || !requested.Contains(itemId))
        {
            return null;
        }

        var title = AuthoringText.Normalize(entry.GetProperty("title").GetString());
        if (string.IsNullOrWhiteSpace(title) || Steps(schemas, entry.GetProperty("steps"), translation) is not { } steps)
        {
            return null;
        }

        var description = Optional(entry, "description");
        var evidence = entry.TryGetProperty("priority_evidence", out var claim) ? claim.GetString() : null;
        var (priority, flagged) = GenerationPriority.Map(evidence, title, description, criteria);
        return new TestCaseDraftItem(itemId, title, description, Optional(entry, "precondition"), steps, priority, flagged);
    }

    private static string? Optional(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var element) ? AuthoringText.Normalize(element.GetString()) : null;

    // The stored document is checked against the same schema a hand-written case is.
    private static string? Steps(ContractSchemaSet schemas, JsonElement proposed, bool emptyActionAllowed)
    {
        var steps = new JsonArray();
        foreach (var step in proposed.EnumerateArray())
        {
            var action = AuthoringText.Normalize(step.GetProperty("action").GetString());
            if (action is null || (!emptyActionAllowed && string.IsNullOrWhiteSpace(action)))
            {
                return null;
            }

            var stored = new JsonObject
            {
                // The schema counts 1.0 as an integer, which GetInt32 refuses by throwing.
                ["no"] = decimal.ToInt32(step.GetProperty("no").GetDecimal()),
                ["action"] = action,
                ["expected"] = AuthoringText.Normalize(step.GetProperty("expected").GetString()),
            };
            if (Optional(step, "data") is { } data)
            {
                stored["data"] = data;
            }

            steps.Add(stored);
        }

        var document = new JsonObject { ["steps"] = steps }.ToJsonString();
        return schemas.Validate(ManualCaseStepsValidator.SchemaKey, Encoding.UTF8.GetBytes(document)).IsValid
            ? document
            : null;
    }
}
