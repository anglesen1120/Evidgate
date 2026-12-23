using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>One bounded, minimal provider request that shows a candidate key is accepted. Never retried.</summary>
internal sealed class AiProviderKeyCheck(
    IServiceProvider services,
    IOptions<HealingProviderOptions> options,
    IOptions<HealingLlmOptions> llmOptions)
{
    private const string Purpose = "key_check";
    private const string Prompt = "ping";

    /// <summary>
    /// Null when the provider accepted the key; otherwise why it is not verified. Nothing the provider answers is kept
    /// or repeated, and an inconclusive answer is not an acceptance.
    /// </summary>
    internal async Task<string?> RefusalAsync(string model, string key, CancellationToken cancellationToken)
    {
        // An adapter that reaches no provider has no key to reject.
        if (options.Value.Kind != HealingProviderKind.Http)
        {
            return null;
        }

        // Its own adapter over a client without the retry strategy: the gateway serves tenants, and this send has none.
        var provider = new HttpHealingLlmProvider(
            services.GetRequiredService<IHttpClientFactory>().CreateClient(HealingLlmHttpClients.KeyCheck), llmOptions);
        var request = new HealingLlmRequest(Guid.Empty, Purpose, null, null, model, Purpose, Prompt, null);
        var call = new HealingProviderCall(new HealingProviderCredential(key), 1);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(llmOptions.Value.KeyCheckTimeout);
        try
        {
            var result = await provider.InvokeAsync(request, call, deadline.Token).ConfigureAwait(false);
            return result.Status switch
            {
                HealingLlmStatuses.Ok => null,
                HealingLlmStatuses.Timeout => "validation_timeout",
                _ => "not_verified",
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return "validation_timeout";
        }
        catch (HealingLlmNotSentException)
        {
            return "not_verified";
        }
    }
}
