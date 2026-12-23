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
        // The real adapter gets a client without the retry strategy; the offline one is already the registered seam.
        var provider = options.Value.Kind == HealingProviderKind.Http
            ? new HttpHealingLlmProvider(
                services.GetRequiredService<IHttpClientFactory>().CreateClient(HealingLlmHttpClients.KeyCheck), llmOptions)
            : services.GetRequiredService<IHealingLlmProvider>();
        var request = new HealingLlmRequest(Guid.Empty, Purpose, null, null, model, Purpose, Prompt, null)
        {
            Credential = new HealingProviderCredential(key),
            MaxOutputTokens = 1,
        };

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(llmOptions.Value.KeyCheckTimeout);
        try
        {
            var result = await provider.InvokeAsync(request, deadline.Token).ConfigureAwait(false);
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
