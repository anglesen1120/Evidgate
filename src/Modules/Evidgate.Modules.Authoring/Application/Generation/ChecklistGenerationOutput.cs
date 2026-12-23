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
internal sealed record ChecklistDraftItem(string Title, string? Description, string Priority, bool PriorityFlagged);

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
                parsed.Add(new ChecklistDraftItem(title, description, priority, flagged));
            }

            return parsed;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
