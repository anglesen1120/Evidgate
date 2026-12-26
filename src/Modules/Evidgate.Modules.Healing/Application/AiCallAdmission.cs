using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>What one call was admitted with. It keeps these until it ends, whatever is published meanwhile.</summary>
/// <param name="CapMicro">The platform's daily ceiling.</param>
/// <param name="AttemptMicro">
/// The micro-credit one attempt holds. For a priced model the gateway replaces the flat estimate with the worst case of
/// the request it actually sends.
/// </param>
/// <param name="Credential">The published key, or null to present the deployment's configured secret.</param>
internal sealed record AiAdmission(long CapMicro, long AttemptMicro, HealingProviderCredential? Credential)
{
    /// <summary>
    /// The output ceiling the caller sized this call with; null keeps the adapter's own. The token hold and the send
    /// read this one value, so a send can never produce more tokens than were held for it.
    /// </summary>
    public int? MaxOutputTokens { get; init; }

    /// <summary>The priced model, or null when the deployment lists none, which leaves the flat estimate.</summary>
    public AiModelSpec? Spec { get; init; }
}

/// <summary>The published AI configuration as a new call takes it.</summary>
internal interface IAiCallAdmission
{
    /// <summary>
    /// The configuration a call of <paramref name="model"/> runs with, or the refusal reason. It reads the published
    /// revision again every time, and refuses when it cannot: a cached value never admits a call.
    /// </summary>
    Task<(AiAdmission? Admission, string? Refusal)> AdmitAsync(string model, CancellationToken cancellationToken);

    /// <summary>The daily ceiling in force now; null when it cannot be read.</summary>
    Task<long?> CapMicroAsync(CancellationToken cancellationToken);
}

/// <inheritdoc cref="IAiCallAdmission"/>
internal sealed class AiCallAdmission(
    IPlatformSettings settings,
    AiModelCatalog catalog,
    ISecretProvider secrets,
    IOptions<HealingProviderOptions> options,
    IOptions<HealingLlmOptions> llmOptions) : IAiCallAdmission
{
    /// <summary>The flat hold of one attempt where no price is known.</summary>
    internal static long FlatAttemptMicro(HealingLlmOptions llm) => Math.Max(1, CreditMath.ToMicro(llm.ReservedCostPerCall));
    public async Task<(AiAdmission? Admission, string? Refusal)> AdmitAsync(string model, CancellationToken cancellationToken)
    {
        var ai = await settings.RequireFreshAsync(AiSettingsContract.Group, cancellationToken).ConfigureAwait(false);
        var capMicro = await CapMicroAsync(cancellationToken).ConfigureAwait(false);
        if (ai is null || capMicro is null)
        {
            return (null, HealingLlmRefusals.HealingUnavailable);
        }

        // A catalog prices every model it serves: a model it lacks is never sent unpriced.
        var spec = catalog.SpecOf(model);
        if (spec is null && catalog.IsConfigured)
        {
            return (null, HealingLlmRefusals.ModelNotSupported);
        }

        HealingProviderCredential? credential = null;
        if (options.Value.Kind == HealingProviderKind.Anthropic)
        {
            // Before any hold, so a missing key leaves nothing reserved.
            if (ai.SecretVersion(AiSettingsContract.ProviderKey) is not null)
            {
                // A published key that cannot be read never falls back to the configured one.
                var key = await settings.ReadSecretAsync(ai, AiSettingsContract.ProviderKey, cancellationToken).ConfigureAwait(false);
                if (!HealingLlmApiKeyHandler.IsPresentable(key))
                {
                    return (null, HealingLlmRefusals.HealingUnavailable);
                }

                credential = new HealingProviderCredential(key!);
            }
            else if ((await HealingLlmApiKeyHandler.ReadKeyAsync(secrets, options.Value, cancellationToken).ConfigureAwait(false)).Fault is not null)
            {
                return (null, HealingLlmRefusals.HealingUnavailable);
            }
        }

        return (new AiAdmission(capMicro.Value, FlatAttemptMicro(llmOptions.Value), credential) { Spec = spec }, null);
    }

    public async Task<long?> CapMicroAsync(CancellationToken cancellationToken)
    {
        var spend = await settings.RequireFreshAsync(AiSettingsContract.SpendGroup, cancellationToken).ConfigureAwait(false);
        return spend is null
            ? null
            : AiSettingsGroups.EffectiveCapMicro(spend.GetInt64(AiSettingsContract.DailyCapMicro), options.Value);
    }
}
