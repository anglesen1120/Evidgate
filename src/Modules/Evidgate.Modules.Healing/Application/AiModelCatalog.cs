using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The priced model catalog a deployment configures, as one JSON array.</summary>
internal sealed class AiModelCatalogOptions
{
    public const string SectionName = "EVIDGATE:Authoring:Generation:Routing";

    public string? CatalogVersion { get; set; }

    public string? Catalog { get; set; }

    internal const int MaxModelLength = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
    };

    /// <summary>Reads the configured array; false when any entry lacks a price or a source, or a model repeats.</summary>
    internal static bool TryParse(string? catalog, out IReadOnlyList<AiModelSpec> models)
    {
        models = [];
        if (string.IsNullOrWhiteSpace(catalog))
        {
            return true;
        }

        Entry[]? entries;
        try
        {
            entries = JsonSerializer.Deserialize<Entry[]>(catalog, Json);
        }
        catch (JsonException)
        {
            return false;
        }

        if (entries is null || !entries.All(IsValid)
            || entries.Select(entry => entry.Model).Distinct(StringComparer.Ordinal).Count() != entries.Length)
        {
            return false;
        }

        models =
        [
            .. entries.Select(entry => new AiModelSpec(
                entry.Model,
                entry.ToPrices(),
                entry.LongPrompt?.AboveTokens,
                entry.LongPrompt?.ToPrices(),
                entry.MaxOutputTokens,
                entry.StructuredOutput,
                entry.Effort)),
        ];
        return true;
    }

    private static bool IsValid(Entry? entry) =>
        entry is { Model.Length: > 0 and <= MaxModelLength, MaxOutputTokens: > 0 }
        && entry.Model.Trim().Length == entry.Model.Length
        && IsPriced(entry.ToPrices())
        && (entry.LongPrompt is not { } step || (step.AboveTokens > 0 && IsPriced(step.ToPrices())))
        && entry.Effort is null or "low" or "medium" or "high"
        && entry.PriceDate != default
        && Uri.TryCreate(entry.PriceSource, UriKind.Absolute, out var source)
        && source.Scheme == Uri.UriSchemeHttps;

    private static bool IsPriced(AiTokenPrices prices) =>
        prices is { Input: > 0 and <= MaxPrice, Output: > 0 and <= MaxPrice, CacheRead: >= 0 and <= MaxPrice, CacheWrite: >= 0 and <= MaxPrice };

    // Far above any published price; it keeps the hold arithmetic away from overflow.
    private const decimal MaxPrice = 10_000m;

    private sealed record Entry
    {
        public required string Model { get; init; }

        public required decimal InputUsdPerMTok { get; init; }

        public required decimal OutputUsdPerMTok { get; init; }

        public required decimal CacheReadUsdPerMTok { get; init; }

        public required decimal CacheWriteUsdPerMTok { get; init; }

        public Step? LongPrompt { get; init; }

        public required int MaxOutputTokens { get; init; }

        public required bool StructuredOutput { get; init; }

        public string? Effort { get; init; }

        public required DateOnly PriceDate { get; init; }

        public required string PriceSource { get; init; }

        internal AiTokenPrices ToPrices() =>
            new(InputUsdPerMTok, OutputUsdPerMTok, CacheReadUsdPerMTok, CacheWriteUsdPerMTok);
    }

    private sealed record Step
    {
        public required long AboveTokens { get; init; }

        public required decimal InputUsdPerMTok { get; init; }

        public required decimal OutputUsdPerMTok { get; init; }

        public required decimal CacheReadUsdPerMTok { get; init; }

        public required decimal CacheWriteUsdPerMTok { get; init; }

        internal AiTokenPrices ToPrices() =>
            new(InputUsdPerMTok, OutputUsdPerMTok, CacheReadUsdPerMTok, CacheWriteUsdPerMTok);
    }
}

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
                "EVIDGATE__AUTHORING__GENERATION__ROUTING__CATALOG must be a JSON array of distinct models, each with "
                + "input, output, cache read and cache write prices, an output limit, a price date and an https source");
        }

        return string.IsNullOrWhiteSpace(options.CatalogVersion)
            ? ValidateOptionsResult.Fail("EVIDGATE__AUTHORING__GENERATION__ROUTING__CATALOGVERSION is required with a catalog")
            : ValidateOptionsResult.Success;
    }
}

/// <summary>
/// The models this deployment can serve and their prices. The offline adapter may run without a catalog; a real provider
/// falls back to the built-in Claude entries, so no call to it is ever unpriced.
/// </summary>
internal sealed class AiModelCatalog
{
    // Published list prices read on 2026-12-27 from platform.claude.com/docs/en/about-claude/pricing.
    private const string BuiltInVersion = "builtin-2026-12-27";

    private static readonly AiModelSpec[] BuiltIn =
    [
        new(
            AiSettingsContract.DefaultGenerationModel,
            new AiTokenPrices(0.10m, 0.50m, 0.01m, 0.125m),
            100_000,
            new AiTokenPrices(0.50m, 2.50m, 0.05m, 0.625m),
            128_000,
            StructuredOutput: true,
            Effort: null),
        new(
            "claude-sonnet-5-6",
            new AiTokenPrices(2m, 10m, 0.10m, 2.50m),
            null,
            null,
            128_000,
            StructuredOutput: true,
            Effort: null),
    ];

    public AiModelCatalog(IOptions<AiModelCatalogOptions> options, IOptions<HealingProviderOptions> provider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(provider);
        if (AiModelCatalogOptions.TryParse(options.Value.Catalog, out var configured) && configured.Count > 0)
        {
            (Models, Version) = (configured, options.Value.CatalogVersion?.Trim());
        }
        else if (provider.Value.Kind == HealingProviderKind.Anthropic)
        {
            (Models, Version) = (BuiltIn, BuiltInVersion);
        }
        else
        {
            Models = [];
        }
    }

    internal IReadOnlyList<AiModelSpec> Models { get; }

    internal string? Version { get; }

    internal bool IsConfigured => Models.Count > 0;

    internal AiModelSpec? SpecOf(string model) =>
        Models.FirstOrDefault(entry => string.Equals(entry.Id, model, StringComparison.Ordinal));
}
