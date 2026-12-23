using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The two settings groups staff change the AI configuration through, and their rules.</summary>
internal static class AiSettingsGroups
{
    /// <summary>The largest ceiling a client can read back exactly; an unconfigured offline adapter runs under it.</summary>
    internal const long UnboundedCapMicro = 9_007_199_254_740_991;

    /// <summary>Models and the provider key; the configured models are the baseline until the first publish.</summary>
    internal static PlatformSettingsGroup Models(IServiceProvider services, IConfiguration configuration)
    {
        const string small = $"{AiModelCatalogOptions.SectionName}:SmallModel";
        const string large = $"{AiModelCatalogOptions.SectionName}:LargeModel";
        return new PlatformSettingsGroup(
            AiSettingsContract.Group,
            schemaVersion: 1,
            [
                new PlatformSettingField(
                    AiSettingsContract.SmallModel, PlatformSettingKind.Text, small, MaxLength: AiModelCatalogOptions.MaxModelLength),
                new PlatformSettingField(
                    AiSettingsContract.LargeModel, PlatformSettingKind.Text, large, MaxLength: AiModelCatalogOptions.MaxModelLength),
            ],
            new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [AiSettingsContract.SmallModel] = configuration[small]?.Trim() ?? string.Empty,
                [AiSettingsContract.LargeModel] = configuration[large]?.Trim() ?? string.Empty,
            },
            [new PlatformSecretSlot(AiSettingsContract.ProviderKey)],
            (candidate, cancellationToken) =>
                services.GetRequiredService<AiSettingsCheck>().CheckAsync(candidate, cancellationToken));
    }

    /// <summary>The platform's daily ceiling; the configured one is the baseline until the first publish.</summary>
    internal static PlatformSettingsGroup Spend(IServiceProvider services)
    {
        var provider = services.GetRequiredService<IOptions<HealingProviderOptions>>().Value;
        // A real provider with no configured ceiling spends nothing; the offline adapter spends nothing anyway.
        var baseline = Math.Min(
            provider.GlobalDailyCap ?? (provider.Kind == HealingProviderKind.Http ? 0 : UnboundedCapMicro),
            UnboundedCapMicro);
        return new PlatformSettingsGroup(
            AiSettingsContract.SpendGroup,
            schemaVersion: 1,
            [
                new PlatformSettingField(
                    AiSettingsContract.DailyCapMicro,
                    PlatformSettingKind.WholeNumber,
                    $"{HealingProviderOptions.SectionName}:{nameof(HealingProviderOptions.GlobalDailyCapMicro)}",
                    Maximum: UnboundedCapMicro),
            ],
            new Dictionary<string, object>(StringComparer.Ordinal) { [AiSettingsContract.DailyCapMicro] = baseline },
            check: (candidate, _) => ValueTask.FromResult(RefuseRaise(candidate)));
    }

    // Operator sessions carry no billing right yet, so nobody may raise the ceiling; everyone may lower it.
    private static Error? RefuseRaise(PlatformSettingsCandidate candidate) =>
        candidate.Proposed.GetProperty(AiSettingsContract.DailyCapMicro).GetInt64()
            > candidate.Current.GetProperty(AiSettingsContract.DailyCapMicro).GetInt64()
            ? Error.Denied("billing_write_required", "raising the daily AI ceiling needs the billing:write right")
            : null;
}

/// <summary>
/// The rules of the model group: only catalog models, and a replacement key is stored only after the provider accepted
/// it. It runs before anything is staged, with no transaction or lock open.
/// </summary>
internal sealed class AiSettingsCheck(
    AiModelCatalog catalog,
    AiProviderKeyCheck keys,
    HealingSystemSwitchReader switches,
    IOptions<HealingProviderOptions> options)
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
            ? catalog.ReserveMicroOf(proposed) is not null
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

        var model = ModelFields
            .Select(field => candidate.Proposed.GetProperty(field).GetString()!)
            .FirstOrDefault(value => value.Length > 0);
        return model is null
            ? "model_required"
            : await keys.RefusalAsync(model, key, cancellationToken).ConfigureAwait(false);
    }

    private static Error Refused(string message, IReadOnlyList<ErrorDetail> details) =>
        Error.Unprocessable("settings_check_failed", message, details);
}
