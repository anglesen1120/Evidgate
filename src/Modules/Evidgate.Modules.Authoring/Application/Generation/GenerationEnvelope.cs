using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>The four data groups of one call.</summary>
/// <param name="Inputs">The inputs, in a fixed order: requirement text, settings, role profile, target node.</param>
/// <param name="InputCodePoints">Unicode code points of the requirement text, for the routing threshold.</param>
internal sealed record GenerationEnvelope(IReadOnlyList<AuthoringLlmInput> Inputs, int InputCodePoints);

/// <summary>
/// Builds the untrusted data inputs of one checklist call and counts their size. Every group is one whole input: a
/// cut in the requirement text could part a secret from its keyword before redaction sees it.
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

    /// <summary>Builds the inputs for one intake and the pinned data beside it.</summary>
    /// <param name="intakeId">The intake the requirement text belongs to.</param>
    /// <param name="intakeText">The extracted requirement text.</param>
    /// <param name="settingsText">The pinned settings document as prompt text.</param>
    /// <param name="profileText">The pinned role profile document as prompt text.</param>
    /// <param name="nodeTitle">The target node's title.</param>
    internal static GenerationEnvelope Build(
        Guid intakeId,
        string intakeText,
        string settingsText,
        string profileText,
        string nodeTitle)
    {
        ArgumentNullException.ThrowIfNull(intakeText);
        ArgumentNullException.ThrowIfNull(settingsText);
        ArgumentNullException.ThrowIfNull(profileText);
        ArgumentNullException.ThrowIfNull(nodeTitle);

        var inputs = new List<AuthoringLlmInput>(4)
        {
            new("intake:" + intakeId.ToString("D", System.Globalization.CultureInfo.InvariantCulture), intakeText),
            new("ai_settings", settingsText),
            new("role_profile", profileText),
            new("target_node_title", nodeTitle),
        };

        return new GenerationEnvelope(inputs, CountCodePoints(intakeText));
    }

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
