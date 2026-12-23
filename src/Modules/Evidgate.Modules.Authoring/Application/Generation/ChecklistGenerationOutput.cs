using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>One checklist item a model proposed, in the form the server stores.</summary>
/// <param name="Title">The item title, in NFC.</param>
/// <param name="Description">The item description in NFC, when the model sent one.</param>
/// <param name="Priority">The stored priority, after <see cref="GenerationPriority.Map"/>.</param>
/// <param name="PriorityFlagged">True when the model's priority claim was not backed by the item text.</param>
internal sealed record ChecklistDraftItem(string Title, string? Description, string Priority, bool PriorityFlagged)
{
    /// <summary>The requirement labels the model named for the item, as sent; empty when it named none.</summary>
    internal IReadOnlyList<string> RequirementRefs { get; init; } = [];

    /// <summary>
    /// Splits the named labels for a run that pinned <paramref name="pins"/> requirement versions: the distinct ones
    /// that name an input, in the order sent, and how many labels named none. A label never falls back to "all inputs".
    /// </summary>
    /// <param name="pins">How many versions the run pinned.</param>
    internal (IReadOnlyList<string> Kept, int Dropped) SplitRefs(int pins)
    {
        var kept = new List<string>(RequirementRefs.Count);
        var dropped = 0;
        foreach (var label in RequirementRefs)
        {
            if (!GenerationRequirementLabels.TryIndex(label, pins, out _))
            {
                dropped++;
            }
            else if (!kept.Contains(label, StringComparer.Ordinal))
            {
                kept.Add(label);
            }
        }

        return (kept, dropped);
    }
}

/// <summary>Parses the only output a checklist generation accepts from a model.</summary>
internal static class ChecklistGenerationOutput
{
    /// <summary>The schema key of <c>contracts/schemas/authoring-generation-checklist.v1.json</c>.</summary>
    internal const string SchemaKey = "authoring-generation-checklist.v1";

    /// <summary>The schema of a translated checklist: the stored text bounds, since it carries stored text.</summary>
    internal const string TranslationSchemaKey = "authoring-generation-checklist-translation.v1";

    /// <summary>
    /// Validates the model output against the checklist schema, composes the text fields to NFC and maps each
    /// item's priority claim through <see cref="GenerationPriority.Map"/>.
    /// </summary>
    /// <param name="schemas">The compiled contract schemas.</param>
    /// <param name="content">The raw model output.</param>
    /// <param name="criteria">The project's priority criteria.</param>
    /// <param name="schemaKey">The schema the answer was asked under.</param>
    /// <returns>
    /// The items, or <c>null</c> when the content is missing, not JSON, refused by the schema, or carries a title
    /// that is blank after trim. Never throws on model output and never echoes content in an exception message.
    /// </returns>
    public static IReadOnlyList<ChecklistDraftItem>? Parse(
        ContractSchemaSet schemas,
        string? content,
        AiSettingsPriorityCriteria criteria,
        string schemaKey = SchemaKey)
    {
        ArgumentNullException.ThrowIfNull(schemas);
        ArgumentNullException.ThrowIfNull(criteria);

        if (string.IsNullOrWhiteSpace(content) || !schemas.Contains(schemaKey))
        {
            return null;
        }

        var verdict = schemas.Validate(schemaKey, Encoding.UTF8.GetBytes(content));
        if (!verdict.IsValid)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(content);
            if (!document.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var parsed = new List<ChecklistDraftItem>(items.GetArrayLength());
            foreach (var item in items.EnumerateArray())
            {
                var title = AuthoringText.Normalize(item.GetProperty("title").GetString());
                if (string.IsNullOrWhiteSpace(title))
                {
                    return null;
                }

                var description = item.TryGetProperty("description", out var descriptionElement)
                    ? AuthoringText.Normalize(descriptionElement.GetString())
                    : null;
                var evidence = item.TryGetProperty("priority_evidence", out var evidenceElement)
                    ? evidenceElement.GetString()
                    : null;
                var (priority, flagged) = GenerationPriority.Map(evidence, title, description, criteria);
                parsed.Add(new ChecklistDraftItem(title, description, priority, flagged) { RequirementRefs = Refs(item) });
            }

            return parsed;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The schema already bounds the array and types its members.
    private static string[] Refs(JsonElement item) =>
        item.TryGetProperty("requirement_refs", out var refs) && refs.ValueKind == JsonValueKind.Array
            ? [.. refs.EnumerateArray().Select(entry => entry.GetString()).OfType<string>()]
            : [];
}
