using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>
/// Maps the priority a model claims for a checklist item to the priority the server stores. The claim is kept only
/// when the item's own text matches a phrase of that same level's criterion in the project's AI settings.
/// </summary>
internal static class GenerationPriority
{
    /// <summary>The priority stored when the claim is missing, unknown or not backed by the item text.</summary>
    internal const string Fallback = "medium";

    private static readonly char[] PhraseSeparators = [',', ';', '\n', '\r'];

    /// <summary>
    /// The stored priority of an item and whether it is flagged for a person to review.
    /// </summary>
    /// <param name="evidence">The model's claimed level: <c>critical</c>, <c>high</c>, <c>medium</c> or <c>low</c>.</param>
    /// <param name="title">The item title.</param>
    /// <param name="description">The item description, when there is one.</param>
    /// <param name="criteria">The project's per-level priority criteria.</param>
    /// <returns>
    /// <c>(evidence, false)</c> when the title or description contains a phrase of the claimed level's criterion
    /// (ordinal, ignoring case, NFC); otherwise <c>("medium", true)</c>. Another level's criterion is never read.
    /// </returns>
    public static (string Priority, bool Flagged) Map(
        string? evidence,
        string title,
        string? description,
        AiSettingsPriorityCriteria criteria)
    {
        ArgumentNullException.ThrowIfNull(criteria);

        var criterion = evidence switch
        {
            "critical" => criteria.Critical,
            "high" => criteria.High,
            "medium" => criteria.Medium,
            "low" => criteria.Low,
            _ => null,
        };
        if (evidence is null || string.IsNullOrWhiteSpace(criterion))
        {
            return (Fallback, true);
        }

        var text = $"{AuthoringText.Normalize(title)}\n{AuthoringText.Normalize(description)}";
        foreach (var raw in criterion.Split(PhraseSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var phrase = AuthoringText.Normalize(raw);
            if (!string.IsNullOrEmpty(phrase) && text.Contains(phrase, StringComparison.OrdinalIgnoreCase))
            {
                return (evidence, false);
            }
        }

        return (Fallback, true);
    }
}
