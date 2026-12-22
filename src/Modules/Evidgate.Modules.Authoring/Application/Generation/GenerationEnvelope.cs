using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>The four data groups of one call, already split to the gateway's input bounds.</summary>
/// <param name="Inputs">The inputs, in a fixed order: requirement chunks, settings, role profile, target node.</param>
/// <param name="InputCodePoints">Unicode code points of the requirement text, for the routing threshold.</param>
internal sealed record GenerationEnvelope(IReadOnlyList<AuthoringLlmInput> Inputs, int InputCodePoints);

/// <summary>
/// Builds the untrusted data inputs of one checklist call and counts their size. The requirement text is split into
/// chunks that never separate a surrogate pair; every other group is one input of its own.
/// </summary>
internal static class GenerationEnvelopeBuilder
{
    private const int ChunkLimit = AuthoringLlmLimits.MaxInputChars;

    /// <summary>Builds the inputs for one intake and the pinned data beside it.</summary>
    /// <param name="intakeId">The intake the requirement text belongs to.</param>
    /// <param name="intakeText">The extracted requirement text.</param>
    /// <param name="settingsJson">The pinned settings document as JSON.</param>
    /// <param name="profileJson">The pinned role profile document as JSON.</param>
    /// <param name="nodeTitle">The target node's title.</param>
    internal static GenerationEnvelope Build(
        Guid intakeId,
        string intakeText,
        string settingsJson,
        string profileJson,
        string nodeTitle)
    {
        ArgumentNullException.ThrowIfNull(intakeText);
        ArgumentNullException.ThrowIfNull(settingsJson);
        ArgumentNullException.ThrowIfNull(profileJson);
        ArgumentNullException.ThrowIfNull(nodeTitle);

        var inputs = new List<AuthoringLlmInput>();
        var prefix = "intake:" + intakeId.ToString("D", System.Globalization.CultureInfo.InvariantCulture) + ":";
        var chunks = Split(intakeText, ChunkLimit);
        for (var index = 0; index < chunks.Count; index++)
        {
            inputs.Add(new AuthoringLlmInput(
                prefix + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                chunks[index]));
        }

        inputs.Add(new AuthoringLlmInput("ai_settings", settingsJson));
        inputs.Add(new AuthoringLlmInput("role_profile", profileJson));
        inputs.Add(new AuthoringLlmInput("target_node_title", nodeTitle));

        return new GenerationEnvelope(inputs, CountCodePoints(intakeText));
    }

    /// <summary>True when the envelope fits every gateway input bound: count, per-input chars and total chars.</summary>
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
            if (input.Text.Length == 0 || input.Text.Length > AuthoringLlmLimits.MaxInputChars)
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

    /// <summary>Splits text into chunks of at most <paramref name="limit"/> UTF-16 chars, never inside a surrogate pair.</summary>
    /// <param name="text">The text to split.</param>
    /// <param name="limit">The largest chunk length.</param>
    internal static IReadOnlyList<string> Split(string text, int limit)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 2);

        if (text.Length == 0)
        {
            return [];
        }

        var chunks = new List<string>((text.Length / limit) + 1);
        var start = 0;
        while (start < text.Length)
        {
            var length = Math.Min(limit, text.Length - start);
            if (start + length < text.Length && char.IsHighSurrogate(text[start + length - 1]) && char.IsLowSurrogate(text[start + length]))
            {
                length--;
            }

            chunks.Add(text.Substring(start, length));
            start += length;
        }

        return chunks;
    }
}
