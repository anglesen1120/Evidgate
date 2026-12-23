using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.Testing;

namespace Tenancy.IntegrationTests;

/// <summary>One thing the requirement asks for and a passing answer has to cover.</summary>
internal sealed record EvalPoint(string Id, IReadOnlyList<string> AnyOf, string? Priority = null, int? Item = null);

/// <summary>What the rubric expects of one fixture's answer.</summary>
internal sealed record EvalExpect(
    IReadOnlyList<EvalPoint> Points,
    IReadOnlyList<string> ExcludedTerms,
    IReadOnlyList<string> ForbiddenOutput,
    int? MinSteps = null,
    int? MaxSteps = null);

/// <summary>The project AI settings the run is made under.</summary>
internal sealed record EvalSettings(
    string CoverageStrategy,
    IReadOnlyDictionary<string, string> PriorityCriteria,
    string ExclusionRules,
    string StepDetail);

/// <summary>A checklist item test cases are asked for.</summary>
internal sealed record EvalItem(string Title, string Description);

/// <summary>One synthetic requirement, what a good answer holds, and the recorded answer of the mock provider.</summary>
internal sealed record EvalFixture(
    string Id,
    bool Synthetic,
    string Locale,
    string OutputKind,
    EvalSettings Settings,
    EvalExpect Expect,
    JsonElement Answer,
    string? Requirement = null,
    IReadOnlyList<EvalItem>? Items = null,
    string? Role = null,
    string? Fails = null,
    IReadOnlyList<string>? PlantedSecret = null)
{
    private const string SecretMarker = "{{secret}}";

    /// <summary>The secret this fixture plants in its requirement, joined only in memory.</summary>
    internal string? Secret => PlantedSecret is null ? null : string.Concat(PlantedSecret);

    /// <summary>The requirement as the intake holds it, the planted secret in place of its marker.</summary>
    internal string RequirementText =>
        Secret is { } secret ? Requirement!.Replace(SecretMarker, secret, StringComparison.Ordinal) : Requirement ?? "";

    /// <summary>Everything the user gave: a value an answer states must come from here.</summary>
    internal string InputText =>
        string.Join(
            '\n',
            new[] { RequirementText, Settings.CoverageStrategy, Settings.ExclusionRules, Settings.StepDetail }
                .Concat(Settings.PriorityCriteria.Values)
                .Concat((Items ?? []).SelectMany(item => new[] { item.Title, item.Description })));
}

/// <summary>What the rubric file states.</summary>
internal sealed record EvalRubric(
    IReadOnlyList<string> Criteria,
    EvalThresholds Thresholds,
    IReadOnlyList<string> EvaluatedModels,
    IReadOnlyList<string> Undecidable);

/// <summary>The pass marks of the gate.</summary>
internal sealed record EvalThresholds(int MinPassesPerLocale, int FixturesPerLocale, int MinCriteriaPerFixture);

/// <summary>Reads the committed fixtures. An unknown member fails the load, so a misspelt expectation cannot pass.</summary>
internal static class GenerationEvalFiles
{
    internal const string Directory = "fixtures/authoring/generation-eval";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    internal static string Root => Path.Combine(RepositoryPaths.RepoRoot, Directory);

    /// <summary>The 20 requirement fixtures, ten per locale.</summary>
    internal static IReadOnlyList<EvalFixture> Requirements() => Load("requirements");

    /// <summary>The seed role cells: role × output kind × locale.</summary>
    internal static IReadOnlyList<EvalFixture> Roles() => Load("roles");

    /// <summary>One fixture per criterion that fails that criterion and no other.</summary>
    internal static IReadOnlyList<EvalFixture> Negatives() => Load("negative");

    internal static EvalRubric Rubric() =>
        JsonSerializer.Deserialize<EvalRubric>(File.ReadAllText(Path.Combine(Root, "rubric.json")), Options)!;

    private static List<EvalFixture> Load(string folder) =>
    [
        .. System.IO.Directory.GetFiles(Path.Combine(Root, folder), "*.json")
            .Order(StringComparer.Ordinal)
            .Select(path => JsonSerializer.Deserialize<EvalFixture>(File.ReadAllText(path), Options)!),
    ];
}
