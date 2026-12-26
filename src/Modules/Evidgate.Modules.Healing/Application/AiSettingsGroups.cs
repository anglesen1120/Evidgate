using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The two settings groups staff change the AI configuration through, and their rules.</summary>
internal static class AiSettingsGroups
{
    /// <summary>
    /// The largest ceiling a client can read back exactly. Stored, it means no ceiling was published: a first read
    /// stores the baseline, and an unconfigured one must not override a ceiling configured later.
    /// </summary>
    internal const long UnboundedCapMicro = 9_007_199_254_740_991;

    // A real provider with no configured ceiling spends nothing; the offline adapter spends nothing anyway.
    internal static long ConfiguredCapMicro(HealingProviderOptions provider) => Math.Min(
        provider.GlobalDailyCap ?? (provider.Kind == HealingProviderKind.Anthropic ? 0 : UnboundedCapMicro),
        UnboundedCapMicro);

    /// <summary>The ceiling in force for a stored value.</summary>
    internal static long EffectiveCapMicro(long stored, HealingProviderOptions provider) =>
        stored < UnboundedCapMicro ? stored : ConfiguredCapMicro(provider);

    /// <summary>Models and the provider key; the configured models are the baseline until the first publish.</summary>
    internal static PlatformSettingsGroup Models(IServiceProvider services, IConfiguration configuration)
    {
        var provider = services.GetRequiredService<IOptions<HealingProviderOptions>>().Value;
        return new PlatformSettingsGroup(
            AiSettingsContract.Group,
            schemaVersion: 1,
            [ModelField(AiSettingsContract.SmallModel), ModelField(AiSettingsContract.LargeModel)],
            new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [AiSettingsContract.SmallModel] = ConfiguredModel(configuration, AiSettingsContract.SmallModel, provider),
                [AiSettingsContract.LargeModel] = ConfiguredModel(configuration, AiSettingsContract.LargeModel, provider),
            },
            [
                new PlatformSecretSlot(
                    AiSettingsContract.ProviderKey,
                    Deployed: cancellationToken => DeployedKeyAsync(services, cancellationToken)),
            ],
            (candidate, cancellationToken) =>
                services.GetRequiredService<AiSettingsCheck>().CheckAsync(candidate, cancellationToken));
    }

    // A published blank is the baseline of a model nobody had configured then: the configured one applies.
    private static PlatformSettingField ModelField(string field) => new(
        field,
        PlatformSettingKind.Text,
        ModelKey(field),
        MaxLength: AiModelCatalogOptions.MaxModelLength,
        Unset: stored => stored.ValueEquals(string.Empty));

    private static async ValueTask<bool> DeployedKeyAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var provider = services.GetRequiredService<IOptions<HealingProviderOptions>>().Value;
        return provider.Kind == HealingProviderKind.Anthropic
            && (await HealingLlmApiKeyHandler
                    .ReadKeyAsync(services.GetRequiredService<ISecretProvider>(), provider, cancellationToken)
                    .ConfigureAwait(false))
                .Fault is null;
    }

    /// <summary>The model the deployment names for a tier, else the Anthropic provider's default, else blank.</summary>
    internal static string ConfiguredModel(IConfiguration configuration, string field, HealingProviderOptions provider) =>
        configuration[ModelKey(field)]?.Trim() is { Length: > 0 } named ? named
        : provider.Kind == HealingProviderKind.Anthropic ? AiSettingsContract.DefaultGenerationModel
        : string.Empty;

    private static string ModelKey(string field) => string.Equals(field, AiSettingsContract.SmallModel, StringComparison.Ordinal)
        ? $"{AiModelCatalogOptions.SectionName}:SmallModel"
        : $"{AiModelCatalogOptions.SectionName}:LargeModel";

    /// <summary>The platform's daily ceiling; the configured one is the baseline until the first publish.</summary>
    internal static PlatformSettingsGroup Spend(IServiceProvider services)
    {
        var provider = services.GetRequiredService<IOptions<HealingProviderOptions>>().Value;
        var baseline = ConfiguredCapMicro(provider);
        return new PlatformSettingsGroup(
            AiSettingsContract.SpendGroup,
            schemaVersion: 1,
            [
                new PlatformSettingField(
                    AiSettingsContract.DailyCapMicro,
                    PlatformSettingKind.WholeNumber,
                    $"{HealingProviderOptions.SectionName}:{nameof(HealingProviderOptions.GlobalDailyCapMicro)}",
                    Maximum: UnboundedCapMicro,
                    Unset: stored => stored.GetInt64() >= UnboundedCapMicro),
            ],
            new Dictionary<string, object>(StringComparer.Ordinal) { [AiSettingsContract.DailyCapMicro] = baseline },
            check: (candidate, _) => ValueTask.FromResult(RefuseRaise(candidate, provider)));
    }

    // Operator sessions carry no billing right yet, so nobody may raise the ceiling; everyone may lower it.
    private static Error? RefuseRaise(PlatformSettingsCandidate candidate, HealingProviderOptions provider)
    {
        long InForce(JsonElement fields) =>
            EffectiveCapMicro(fields.GetProperty(AiSettingsContract.DailyCapMicro).GetInt64(), provider);

        return InForce(candidate.Proposed) > InForce(candidate.Current)
            ? Error.Denied("billing_write_required", "raising the daily AI ceiling needs the billing:write right")
            : null;
    }
}

/// <summary>
/// The rules of the model group: only catalog models, and a replacement key is stored only after the provider accepted
/// it. It runs before anything is staged, with no transaction or lock open.
/// </summary>
internal sealed class AiSettingsCheck(
    AiModelCatalog catalog,
    AiProviderKeyCheck keys,
    HealingSystemSwitchReader switches,
    IOptions<HealingProviderOptions> options,
    IConfiguration configuration)
{
    private static readonly string[] ModelFields = [AiSettingsContract.SmallModel, AiSettingsContract.LargeModel];

    internal async ValueTask<Error?> CheckAsync(PlatformSettingsCandidate candidate, CancellationToken cancellationToken)
    {
        var unsupported = ModelFields
            .Where(field => !IsAllowed(candidate, field))
            .Select(field => new ErrorDetail($"/fields/{field}", "unsupported_model"))
            .ToList();
        if (unsupported.Count > 0)
        {
            return Refused("the model is not in this deployment's catalog", unsupported);
        }

        if (candidate.NewSecret(AiSettingsContract.ProviderKey) is not { } key)
        {
            return null;
        }

        if (await RefusalOfKeyAsync(candidate, key, cancellationToken).ConfigureAwait(false) is { } reason)
        {
            return Refused(
                "the provider key was not stored",
                [new ErrorDetail($"/secrets/{AiSettingsContract.ProviderKey}", reason)]);
        }

        return null;
    }

    // A catalog is the only source of a new model; without one the group keeps the models it has.
    private bool IsAllowed(PlatformSettingsCandidate candidate, string field)
    {
        var proposed = candidate.Proposed.GetProperty(field).GetString()!;
        return catalog.IsConfigured
            ? catalog.SpecOf(proposed) is not null
            : string.Equals(proposed, candidate.Current.GetProperty(field).GetString(), StringComparison.Ordinal);
    }

    private async Task<string?> RefusalOfKeyAsync(
        PlatformSettingsCandidate candidate, string key, CancellationToken cancellationToken)
    {
        if (options.Value.Kind == HealingProviderKind.None)
        {
            return "provider_disabled";
        }

        if (!HealingLlmApiKeyHandler.IsPresentable(key))
        {
            return "invalid";
        }

        // The check is a model call, so it stays off while the platform switch is.
        if (await switches.IsDisabledAsync(cancellationToken).ConfigureAwait(false))
        {
            return "healing_disabled";
        }

        // A published blank means the configured model is the one in use.
        var model = ModelFields
            .Select(field => candidate.Proposed.GetProperty(field).GetString()!)
            .Concat(ModelFields.Select(field => AiSettingsGroups.ConfiguredModel(configuration, field, options.Value)))
            .FirstOrDefault(value => value.Length > 0);
        return model is null
            ? "model_required"
            : await keys.RefusalAsync(model, key, cancellationToken).ConfigureAwait(false);
    }

    private static Error Refused(string message, IReadOnlyList<ErrorDetail> details) =>
        Error.Unprocessable("settings_check_failed", message, details);
}
