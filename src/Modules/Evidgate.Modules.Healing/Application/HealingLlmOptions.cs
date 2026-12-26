using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The time budget and the hold estimate of the healing LLM gateway. No configuration key: the defaults are in code.</summary>
internal sealed class HealingLlmOptions
{
    /// <summary>The one deadline of a gateway call, shared by its attempts and by a rate-limit wait.</summary>
    internal TimeSpan ExchangeTimeout { get; set; } = HealingLlmTimes.ExchangeTimeout;

    /// <summary>
    /// The output tokens one call may produce, held in the budget together with the prompt's estimate before the provider
    /// is called. A deployment-neutral ceiling; a model's own limit can only lower it.
    /// </summary>
    internal int ReservedOutputTokens { get; set; } = 1024;

    /// <summary>
    /// The cost held in the budget for one call of a model the catalog does not price, replaced by the provider's
    /// reported cost afterwards.
    /// </summary>
    internal decimal ReservedCostPerCall { get; set; } = 0.05m;

    /// <summary>How long one check of a candidate key may take before it counts as not verified.</summary>
    internal TimeSpan KeyCheckTimeout { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>The clients the provider is reached through, and the bounds of one exchange.</summary>
internal static class HealingLlmHttpClients
{
    /// <summary>The client a candidate key is checked through: the same handlers as the adapter's own.</summary>
    internal const string KeyCheck = "healing-llm-key-check";

    /// <summary>The path the adapter posts to, relative to the configured base address.</summary>
    internal const string MessagesPath = "v1/messages";

    /// <summary>Hard ceiling on the streamed response; the longest legal answer stays well below it.</summary>
    internal const int MaxResponseBytes = 8 * 1024 * 1024;

    /// <summary>Hard ceiling on the answer text collected from the stream.</summary>
    internal const int MaxTextChars = 1024 * 1024;
}
