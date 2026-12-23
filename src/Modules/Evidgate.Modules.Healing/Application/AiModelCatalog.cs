using System.Globalization;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The models this deployment installed and their prices, bound beside the routing they serve.</summary>
internal sealed class AiModelCatalogOptions
{
    /// <summary>The section the hosts bind.</summary>
    public const string SectionName = "EVIDGATE:Authoring:Generation:Routing";

    /// <summary>The name of this list of models, required with <see cref="Catalog"/>.</summary>
    public string? CatalogVersion { get; set; }

    /// <summary>
    /// <c>model=micro</c> pairs separated by commas: each supported model with the micro-credit one attempt holds.
    /// Unset means no catalog, and then staff can change no model.
    /// </summary>
    public string? Catalog { get; set; }

    /// <summary>The longest model id a generation row stores.</summary>
    internal const int MaxModelLength = 200;

    /// <summary>The entries of <paramref name="catalog"/>, or false when the text is not a catalog.</summary>
    internal static bool TryParse(string? catalog, out IReadOnlyList<AiModel> models)
    {
        var parsed = new List<AiModel>();
        models = parsed;
        foreach (var pair in (catalog ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.LastIndexOf('=');
            var id = separator > 0 ? pair[..separator].Trim() : string.Empty;
            if (id.Length is 0 or > MaxModelLength
                || !long.TryParse(pair.AsSpan(separator + 1).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var micro)
                || micro <= 0
                || parsed.Exists(model => string.Equals(model.Id, id, StringComparison.Ordinal)))
            {
                return false;
            }

            parsed.Add(new AiModel(id, micro));
        }

        return true;
    }
}

/// <summary>A catalog that does not parse, or has no version, stops the start instead of refusing calls later.</summary>
internal sealed class AiModelCatalogOptionsValidator : IValidateOptions<AiModelCatalogOptions>
{
    public ValidateOptionsResult Validate(string? name, AiModelCatalogOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Catalog))
        {
            return ValidateOptionsResult.Success;
        }

        if (!AiModelCatalogOptions.TryParse(options.Catalog, out var models) || models.Count == 0)
        {
            return ValidateOptionsResult.Fail(
                "EVIDGATE__AUTHORING__GENERATION__ROUTING__CATALOG must be 'model=micro' pairs with distinct models and positive prices");
        }

        return string.IsNullOrWhiteSpace(options.CatalogVersion)
            ? ValidateOptionsResult.Fail("EVIDGATE__AUTHORING__GENERATION__ROUTING__CATALOGVERSION is required with a catalog")
            : ValidateOptionsResult.Success;
    }
}

/// <summary>One supported model.</summary>
/// <param name="Id">The model id the provider is asked for.</param>
/// <param name="ReserveMicro">The micro-credit one attempt holds.</param>
internal sealed record AiModel(string Id, long ReserveMicro);

/// <summary>The installed model catalog: the only source of the models staff may choose and of their prices.</summary>
internal sealed class AiModelCatalog
{
    private readonly long _defaultReserveMicro;

    public AiModelCatalog(IOptions<AiModelCatalogOptions> options, IOptions<HealingLlmOptions> llmOptions)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(llmOptions);
        Models = AiModelCatalogOptions.TryParse(options.Value.Catalog, out var models) ? models : [];
        Version = Models.Count > 0 ? options.Value.CatalogVersion?.Trim() : null;
        _defaultReserveMicro = Math.Max(1, CreditMath.ToMicro(llmOptions.Value.ReservedCostPerCall));
    }

    internal IReadOnlyList<AiModel> Models { get; }

    internal string? Version { get; }

    /// <summary>True when the deployment listed its models; without a list no model can be changed here.</summary>
    internal bool IsConfigured => Models.Count > 0;

    /// <summary>
    /// The micro-credit one attempt of <paramref name="model"/> holds, or null when a configured catalog does not list
    /// it. Without a catalog every model is held at the adapter's default.
    /// </summary>
    internal long? ReserveMicroOf(string model)
    {
        if (!IsConfigured)
        {
            return _defaultReserveMicro;
        }

        return Models.FirstOrDefault(entry => string.Equals(entry.Id, model, StringComparison.Ordinal))?.ReserveMicro;
    }

    /// <summary>The estimate for <paramref name="model"/>; an unlisted one is quoted at the default and refused later.</summary>
    internal long QuoteMicroOf(string? model) => (model is null ? null : ReserveMicroOf(model)) ?? _defaultReserveMicro;
}
