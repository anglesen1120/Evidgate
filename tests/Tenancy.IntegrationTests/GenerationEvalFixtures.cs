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

/// <summary>What the verdict table and the gate say about a fixture, whichever action it drives.</summary>
internal interface IEvalCell
{
    string Id { get; }

    /// <summary>The platform seed of a role cell, or null for a requirement fixture.</summary>
    string? Role { get; }

    string OutputKind { get; }

    string Locale { get; }

    /// <summary>The check a negative fixture fails, or null.</summary>
    string? Fails { get; }
}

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
    IReadOnlyList<string>? PlantedSecret = null) : IEvalCell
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

/// <summary>
/// One recorded answer of a result text action under a platform seed. The facts are never written here: they are read
/// from the frozen run and the stored decision of the test world.
/// </summary>
/// <param name="Action">The action: <c>release_summary</c> or <c>failure_triage</c>.</param>
/// <param name="Role">The platform seed the run is pinned to.</param>
/// <param name="Expect">What a passing text holds; the steps bounds are unused.</param>
/// <param name="Answer">The recorded answer; <c>{{secret}}</c> in a string is replaced in memory.</param>
/// <param name="PlantedSecret">A secret written in parts, planted in the world's stored names; null plants none.</param>
/// <param name="Fails">The one check a negative fixture fails; null for a fixture that passes.</param>
internal sealed record EvalResultFixture(
    string Id,
    bool Synthetic,
    string Locale,
    string Action,
    string Role,
    EvalExpect Expect,
    JsonElement Answer,
    IReadOnlyList<string>? PlantedSecret = null,
    string? Fails = null) : IEvalCell
{
    private const string SecretMarker = "{{secret}}";

    /// <summary>A result text is asked for by its action, which is also its output kind.</summary>
    public string OutputKind => Action;

    /// <summary>The secret this fixture plants, joined only in memory.</summary>
    internal string? Secret => PlantedSecret is null ? null : string.Concat(PlantedSecret);

    /// <summary>The recorded answer as the model returns it, the planted secret in place of its marker.</summary>
    internal string AnswerText =>
        Secret is { } secret
            ? Answer.GetRawText().Replace(SecretMarker, secret, StringComparison.Ordinal)
            : Answer.GetRawText();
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
    internal static IReadOnlyList<EvalFixture> Requirements() => Load<EvalFixture>("requirements");

    /// <summary>The seed role cells: role × output kind × locale.</summary>
    internal static IReadOnlyList<EvalFixture> Roles() => Load<EvalFixture>("roles");

    /// <summary>One fixture per criterion that fails that criterion and no other.</summary>
    internal static IReadOnlyList<EvalFixture> Negatives() => Load<EvalFixture>("negative");

    /// <summary>The release summary and failure triage fixtures: PM and Dev seed × locale.</summary>
    internal static IReadOnlyList<EvalResultFixture> Results() => Load<EvalResultFixture>("results");

    /// <summary>One fixture per result text check, each failing that check and no other.</summary>
    internal static IReadOnlyList<EvalResultFixture> ResultNegatives() => Load<EvalResultFixture>("results-negative");

    internal static EvalRubric Rubric() =>
        JsonSerializer.Deserialize<EvalRubric>(File.ReadAllText(Path.Combine(Root, "rubric.json")), Options)!;

    private static List<T> Load<T>(string folder) =>
    [
        .. System.IO.Directory.GetFiles(Path.Combine(Root, folder), "*.json")
            .Order(StringComparer.Ordinal)
            .Select(path => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options)!),
    ];
}
