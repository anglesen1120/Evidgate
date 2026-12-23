using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>
/// The model tiers and the size thresholds that route a generation to one of them. Every member is optional on
/// purpose: nothing here has a default and no model name lives in code, so a deployment that sets none of them
/// gets a refused generation instead of a guessed model. The host does not validate these at boot; a missing or
/// unusable value is judged per call by <see cref="GenerationRouting.Resolve"/>.
/// </summary>
internal sealed class GenerationRoutingOptions
{
    /// <summary>Configuration section: <c>EVIDGATE__AUTHORING__GENERATION__ROUTING__*</c>.</summary>
    internal const string SectionName = "EVIDGATE:Authoring:Generation:Routing";

    /// <summary>Model of the small tier.</summary>
    public string? SmallModel { get; set; }

    /// <summary>Model of the large tier.</summary>
    public string? LargeModel { get; set; }

    /// <summary>Largest input, in code points, that still runs on the small tier.</summary>
    public int? SmallMaxInputChars { get; set; }

    /// <summary>Largest scope, in items, that still runs on the small tier.</summary>
    public int? SmallMaxScopeItems { get; set; }
}

/// <summary>The tier and model one generation runs on.</summary>
/// <param name="Tier"><c>small</c> or <c>large</c>.</param>
/// <param name="Model">The configured model of that tier.</param>
internal sealed record GenerationRoute(string Tier, string Model);

/// <summary>The models of the two tiers as the published AI settings name them.</summary>
internal sealed record GenerationModels(string Small, string Large);

/// <summary>Chooses the model tier of a generation from the size of its input.</summary>
internal sealed class GenerationRouting(IOptionsMonitor<GenerationRoutingOptions> options)
{
    /// <summary>The tier name of a small input.</summary>
    internal const string Small = "small";

    /// <summary>The tier name of a large input.</summary>
    internal const string Large = "large";

    /// <summary>
    /// A run is small when both the input and the scope are within their thresholds, large otherwise.
    /// </summary>
    /// <param name="action">The generation action; only a served action is routed.</param>
    /// <param name="inputCodePoints">Size of the assembled input in code points.</param>
    /// <param name="scopeItems">Number of scope items the generation covers.</param>
    /// <param name="published">The published models; null until the first publish, when the configured ones apply.</param>
    /// <returns>
    /// The route, or <c>null</c> (fail closed) for another action or when either model is missing or blank or either
    /// threshold is missing or not positive — the tier not chosen is judged too, so a half-configured deployment
    /// never runs.
    /// </returns>
    public GenerationRoute? Resolve(
        string action, int inputCodePoints, int scopeItems, GenerationModels? published = null)
    {
        if (!GenerationActionSpec.IsServed(action))
        {
            return null;
        }

        var current = options.CurrentValue;
        // A published blank is the stored baseline of a tier nobody configured then: the configured one applies.
        var smallModel = string.IsNullOrWhiteSpace(published?.Small) ? current.SmallModel : published.Small;
        var largeModel = string.IsNullOrWhiteSpace(published?.Large) ? current.LargeModel : published.Large;
        if (string.IsNullOrWhiteSpace(smallModel) || string.IsNullOrWhiteSpace(largeModel)
            || current.SmallMaxInputChars is not > 0 || current.SmallMaxScopeItems is not > 0)
        {
            return null;
        }

        var small = inputCodePoints <= current.SmallMaxInputChars && scopeItems <= current.SmallMaxScopeItems;

        return small
            ? new GenerationRoute(Small, smallModel.Trim())
            : new GenerationRoute(Large, largeModel.Trim());
    }
}
