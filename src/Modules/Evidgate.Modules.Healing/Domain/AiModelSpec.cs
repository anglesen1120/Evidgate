using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Healing.Domain;

/// <summary>US dollars per million tokens, which is the same number as micro-credit per token.</summary>
internal sealed record AiTokenPrices(decimal Input, decimal Output, decimal CacheRead, decimal CacheWrite);

/// <summary>One priced model of the deployment's catalog.</summary>
internal sealed record AiModelSpec(
    string Id,
    AiTokenPrices Prices,
    long? LongPromptAbove,
    AiTokenPrices? LongPrompt,
    int MaxOutputTokens,
    bool StructuredOutput,
    string? Effort)
{
    // A token covers at least one byte, so bytes bound the prompt; this covers the framing the provider adds.
    internal const int InputOverheadTokens = 4096;

    /// <summary>What a reported usage costs, rounded up to a whole micro-credit.</summary>
    internal long CostMicro(HealingLlmUsage usage)
    {
        var prompt = (decimal)usage.InputTokens + usage.CacheReadTokens + usage.CacheWriteTokens;
        var prices = LongPrompt is not null && LongPromptAbove is { } above && prompt > above ? LongPrompt : Prices;
        return ToWhole(
            (usage.InputTokens * prices.Input)
            + (usage.OutputTokens * prices.Output)
            + (usage.CacheReadTokens * prices.CacheRead)
            + (usage.CacheWriteTokens * prices.CacheWrite));
    }

    /// <summary>The most one attempt can cost: the whole prompt at its dearest rate and every output token used.</summary>
    /// <param name="inputBytes">UTF-8 bytes of everything sent as prompt, schema included.</param>
    /// <param name="maxOutputTokens">The output ceiling sent with the request.</param>
    internal long WorstCaseMicro(long inputBytes, int maxOutputTokens)
    {
        var inputBound = inputBytes + InputOverheadTokens;
        var input = Math.Max(Prices.Input, Prices.CacheWrite);
        var output = Prices.Output;
        if (LongPrompt is not null && LongPromptAbove is { } above && inputBound > above)
        {
            input = Math.Max(input, Math.Max(LongPrompt.Input, LongPrompt.CacheWrite));
            output = Math.Max(output, LongPrompt.Output);
        }

        return Math.Max(1, ToWhole((inputBound * input) + (maxOutputTokens * output)));
    }

    private static long ToWhole(decimal micro) =>
        micro >= long.MaxValue ? long.MaxValue : (long)decimal.Ceiling(micro);
}
