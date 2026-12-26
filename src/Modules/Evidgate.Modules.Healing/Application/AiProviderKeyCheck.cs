using System.Security.Cryptography;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>One bounded, minimal provider request that shows a candidate key is accepted. Never retried.</summary>
internal sealed class AiProviderKeyCheck(
    IServiceProvider services,
    IOptions<HealingProviderOptions> options,
    IOptions<HealingLlmOptions> llmOptions,
    TimeProvider time)
{
    private const string Purpose = "key_check";
    private const string Prompt = "ping";

    // Enough for a few words; the answer is thrown away.
    private const int MaxTokens = 16;

    /// <summary>
    /// Null when the provider accepted the key; otherwise why it is not verified. Nothing the provider answers is kept
    /// or repeated, and an inconclusive answer is not an acceptance.
    /// </summary>
    internal async Task<string?> RefusalAsync(string model, string key, CancellationToken cancellationToken)
    {
        // An adapter that reaches no provider has no key to reject.
        if (options.Value.Kind != HealingProviderKind.Anthropic)
        {
            return null;
        }

        // Its own adapter over its own client. The short deadline leaves no room for the adapter's one resend.
        var provider = ActivatorUtilities.CreateInstance<AnthropicMessagesProvider>(
            services,
            services.GetRequiredService<IHttpClientFactory>().CreateClient(HealingLlmHttpClients.KeyCheck));
        var request = new HealingLlmRequest(Guid.Empty, Purpose, null, null, model, Purpose, Prompt, null);
        var call = new HealingProviderCall(new HealingProviderCredential(key), MaxTokens)
        {
            SessionId = RandomNumberGenerator.GetHexString(32, lowercase: true),
            Deadline = time.GetUtcNow() + llmOptions.Value.KeyCheckTimeout,
        };

        try
        {
            var result = await provider.InvokeAsync(request, call, cancellationToken).ConfigureAwait(false);

            // Usage means the provider ran the model for this key, however the answer ended.
            return result switch
            {
                { Usage: not null } => null,
                { Status: HealingLlmStatuses.Timeout } => "validation_timeout",
                _ => "not_verified",
            };
        }
        catch (HealingLlmNotSentException)
        {
            return "not_verified";
        }
    }
}
