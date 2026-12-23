using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>The data groups of one call.</summary>
/// <param name="Inputs">The inputs, in a fixed order: the records, settings, role profile, run note, target.</param>
/// <param name="InputCodePoints">Unicode code points of the records, for the routing threshold.</param>
internal sealed record GenerationEnvelope(IReadOnlyList<AuthoringLlmInput> Inputs, int InputCodePoints);

/// <summary>
/// Builds the untrusted data inputs of one call and counts their size. Every record is one whole input: a cut in its
/// text could part a secret from its keyword before redaction sees it.
/// </summary>
internal static class GenerationEnvelopeBuilder
{
    /// <summary>
    /// Writes a pinned document as <c>path: value</c> lines. Strings stay as written: any escaping would hide or
    /// split a value that redaction has to match.
    /// </summary>
    /// <param name="document">The settings or role profile document.</param>
    internal static string PromptText(JsonNode document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var text = new StringBuilder();
        AppendLines(text, string.Empty, document);
        return text.ToString();
    }

    private static void AppendLines(StringBuilder text, string path, JsonNode? node)
    {
        switch (node)
        {
            case JsonObject members:
                foreach (var (name, value) in members)
                {
                    AppendLines(text, path.Length == 0 ? name : path + "." + name, value);
                }

                break;
            case JsonArray items:
                for (var index = 0; index < items.Count; index++)
                {
                    AppendLines(text, path + "[" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]", items[index]);
                }

                break;
            case not null:
                var scalar = node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString();
                text.Append(path).Append(": ").Append(scalar).Append('\n');
                break;
        }
    }

    /// <summary>Builds the inputs of one run: its records, then the pinned data, then what follows them.</summary>
    /// <param name="source">What the run reads from the project.</param>
    /// <param name="settingsText">The pinned settings document as prompt text.</param>
    /// <param name="profileText">The pinned role profile document as prompt text, or null without a profile.</param>
    /// <param name="runNote">The redacted note of this run, or null. It is data, never part of the instructions.</param>
    internal static GenerationEnvelope Build(
        GenerationSource source, string settingsText, string? profileText, string? runNote)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settingsText);

        AuthoringLlmInput[] inputs =
        [
            .. source.Records,
            new("ai_settings", settingsText),
            .. Optional("role_profile", profileText),
            .. Optional("run_note", runNote),
            .. source.Target,
        ];

        return new GenerationEnvelope(inputs, source.InputCodePoints);
    }

    private static AuthoringLlmInput[] Optional(string sourceId, string? text) =>
        text is null ? [] : [new(sourceId, text)];

    /// <summary>True when the envelope fits every gateway input bound: count, empty inputs and total chars.</summary>
    /// <param name="envelope">The built envelope.</param>
    internal static bool Fits(GenerationEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        if (envelope.Inputs.Count is 0 or > AuthoringLlmLimits.MaxInputs)
        {
            return false;
        }

        var total = 0;
        foreach (var input in envelope.Inputs)
        {
            if (input.Text.Length == 0)
            {
                return false;
            }

            total += input.Text.Length;
            if (total > AuthoringLlmLimits.MaxTotalChars)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Counts Unicode code points, so a surrogate pair counts once.</summary>
    /// <param name="text">The text to measure.</param>
    internal static int CountCodePoints(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var count = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                index++;
            }

            count++;
        }

        return count;
    }
}
