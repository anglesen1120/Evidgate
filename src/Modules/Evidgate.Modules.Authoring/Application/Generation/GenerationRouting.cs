using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>
/// The model tiers, the size thresholds that route a generation to one of them and the output ceiling of each action.
/// The models and thresholds have no default on purpose and no model name lives in code, so a deployment that sets
/// none of them gets a refused generation instead of a guessed model. The host does not validate these at boot; a
/// missing or unusable value is judged per call by <see cref="GenerationRouting.Resolve"/>.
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

    /// <summary>The output ceilings: <c>...__ROUTING__MAXOUTPUTTOKENS__*</c>.</summary>
    public GenerationOutputLimits MaxOutputTokens { get; init; } = new();
}

/// <summary>
/// The most output tokens one answer of each action may take. A cut-off answer fails after two attempts the platform
/// pays for, and the token hold grows with the ceiling, so each action has its own. The defaults hold the largest
/// answer the evaluation measures: ten items with their cases and steps in Vietnamese. A first generation may
/// validly answer with more than that and is then cut off. A translation is as long as its source, so it gets the
/// ceiling of what it translates.
/// </summary>
internal sealed class GenerationOutputLimits
{
    /// <summary>A checklist from intake or requirement text.</summary>
    public int Checklist { get; set; } = 16_384;

    /// <summary>Test cases for checklist items or a bug.</summary>
    public int TestCase { get; set; } = 32_768;

    /// <summary>At most ten rewritten checklist items.</summary>
    public int RebuildChecklist { get; set; } = 16_384;

    /// <summary>At most ten rewritten cases.</summary>
    public int RebuildTestCase { get; set; } = 32_768;

    /// <summary>At most ten translated checklist items.</summary>
    public int TranslateChecklist { get; set; } = 16_384;

    /// <summary>At most ten translated cases.</summary>
    public int TranslateTestCase { get; set; } = 32_768;

    /// <summary>Twelve short statements about a release.</summary>
    public int ReleaseSummary { get; set; } = 4_096;

    /// <summary>Twelve observations about failed tests, each with its next check.</summary>
    public int FailureTriage { get; set; } = 8_192;

    /// <summary>True when every ceiling is a positive number.</summary>
    internal bool AllPositive =>
        Checklist > 0 && TestCase > 0 && RebuildChecklist > 0 && RebuildTestCase > 0
        && TranslateChecklist > 0 && TranslateTestCase > 0 && ReleaseSummary > 0 && FailureTriage > 0;

    /// <summary>The ceiling of <paramref name="spec"/>.</summary>
    /// <param name="spec">The action the run places.</param>
    internal int For(GenerationActionSpec spec) => (spec.Action, spec.OutputKind) switch
    {
        (GenerationActionSpec.ChecklistAction, _) => Checklist,
        (GenerationActionSpec.TestCaseAction, _) => TestCase,
        (GenerationActionSpec.RebuildAction, GenerationActionSpec.ChecklistAction) => RebuildChecklist,
        (GenerationActionSpec.RebuildAction, _) => RebuildTestCase,
        (GenerationActionSpec.TranslateAction, GenerationActionSpec.ChecklistAction) => TranslateChecklist,
        (GenerationActionSpec.TranslateAction, _) => TranslateTestCase,
        (GenerationActionSpec.ReleaseSummaryAction, _) => ReleaseSummary,
        (GenerationActionSpec.FailureTriageAction, _) => FailureTriage,
        _ => throw new ArgumentOutOfRangeException(nameof(spec), spec.Action, "no output ceiling for this action"),
    };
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

    /// <summary>The output ceiling of one call of <paramref name="spec"/>.</summary>
    /// <param name="spec">The action the run places.</param>
    public int MaxOutputTokens(GenerationActionSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        return options.CurrentValue.MaxOutputTokens.For(spec);
    }

    /// <summary>
    /// A run is small when both the input and the scope are within their thresholds, large otherwise.
    /// </summary>
    /// <param name="action">The generation action; only a served action is routed.</param>
    /// <param name="inputCodePoints">Size of the assembled input in code points.</param>
    /// <param name="scopeItems">Number of scope items the generation covers.</param>
    /// <param name="published">The published models; null until the first publish, when the configured ones apply.</param>
    /// <returns>
    /// The route, or <c>null</c> (fail closed) for another action or when either model is missing or blank or either
    /// threshold is missing or not positive, or when an output ceiling is not positive — the tier not chosen is judged
    /// too, so a half-configured deployment never runs.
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
            || current.SmallMaxInputChars is not > 0 || current.SmallMaxScopeItems is not > 0
            || !current.MaxOutputTokens.AllPositive)
        {
            return null;
        }

        var small = inputCodePoints <= current.SmallMaxInputChars && scopeItems <= current.SmallMaxScopeItems;

        return small
            ? new GenerationRoute(Small, smallModel.Trim())
            : new GenerationRoute(Large, largeModel.Trim());
    }
}
