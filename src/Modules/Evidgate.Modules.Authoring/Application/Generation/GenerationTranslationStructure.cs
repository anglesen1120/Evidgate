using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.SharedKernel.Security;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>
/// What a translation must carry over unchanged. A model's translation is checked, not trusted: every number,
/// placeholder, URL and quoted identifier of a field stays in that field, and a case keeps its steps.
/// </summary>
internal static partial class GenerationTranslationStructure
{
    private static readonly string[] StepMembers = ["action", "expected", "data"];

    /// <summary>True when the translated checklist item kept its source's structure.</summary>
    /// <param name="source">The item as sent.</param>
    /// <param name="item">The translation.</param>
    internal static bool Keeps(GenerationTarget source, ChecklistDraftItem item) =>
        Field(source.Title, item.Title) && Field(source.Description, item.Description);

    /// <summary>True when the translated case kept its source's structure.</summary>
    /// <param name="source">The case as sent.</param>
    /// <param name="draft">The translation.</param>
    internal static bool Keeps(GenerationTarget source, TestCaseDraftItem draft) =>
        Field(source.Title, draft.Title)
        && Field(source.Description, draft.Description)
        && Field(source.Precondition, draft.Precondition)
        && Steps(source.StepsJson!, draft.StepsJson);

    private static bool Steps(string source, string translated)
    {
        using var before = JsonDocument.Parse(source);
        using var after = JsonDocument.Parse(translated);
        var sent = before.RootElement.GetProperty("steps");
        var answered = after.RootElement.GetProperty("steps");
        if (sent.GetArrayLength() != answered.GetArrayLength())
        {
            return false;
        }

        for (var index = 0; index < sent.GetArrayLength(); index++)
        {
            if (sent[index].GetProperty("no").GetDecimal() != answered[index].GetProperty("no").GetDecimal()
                || !StepMembers.All(member => Field(Text(sent[index], member), Text(answered[index], member))))
            {
                return false;
            }
        }

        return true;
    }

    private static string? Text(JsonElement step, string member) =>
        step.TryGetProperty(member, out var value) ? value.GetString() : null;

    // An empty field stays empty: an unknown expected result must not be invented by translating it.
    private static bool Field(string? source, string? translated)
    {
        // The model saw the field as the prompt carries it (a pasted zero-width space is gone), so compare that.
        source = source is null ? null : InvisibleCharacters.AsPromptReads(source);
        translated = translated is null ? null : InvisibleCharacters.AsPromptReads(translated);
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(translated))
        {
            return string.IsNullOrWhiteSpace(source) && string.IsNullOrWhiteSpace(translated);
        }

        var kept = Tokens(translated);
        return Tokens(source).All(token => kept.TryGetValue(token.Key, out var count) && count >= token.Value);
    }

    /// <summary>The numbers, placeholders, URLs and quoted identifiers of a text, with their counts.</summary>
    internal static Dictionary<string, int> Tokens(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormC);
        var tokens = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pattern in (ReadOnlySpan<Regex>)[Url(), Placeholder(), Number(), Quoted()])
        {
            foreach (Match match in pattern.Matches(normalized))
            {
                var token = match.Groups["id"] is { Success: true } id ? id.Value : match.Value;
                token = token.TrimEnd('.', ',', ';', ':', '!', '?');
                tokens[token] = tokens.GetValueOrDefault(token) + 1;
            }
        }

        return tokens;
    }

    [GeneratedRegex("""https?://[^\s"'<>()“”‘’`]+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Url();

    [GeneratedRegex(
        """\{\{[^{}\n]*\}\}|\$\{[^{}\n]*\}|\{[^{}\s]*\}|<[A-Za-z_][A-Za-z0-9_.-]*>|%[sd]""",
        RegexOptions.CultureInvariant,
        1000)]
    private static partial Regex Placeholder();

    [GeneratedRegex("""\d+(?:[.,:]\d+)*""", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Number();

    // An identifier has no spaces; a quoted phrase is prose and is translated. An apostrophe inside a word opens nothing.
    [GeneratedRegex(
        """`(?<id>[^`\s]+)`|"(?<id>[^"\s]+)"|“(?<id>[^”\s]+)”|‘(?<id>[^’\s]+)’|(?<![\p{L}\p{N}])'(?<id>[^'\s]+)'(?![\p{L}\p{N}])""",
        RegexOptions.CultureInvariant,
        1000)]
    private static partial Regex Quoted();
}
