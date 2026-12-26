using System.Text.Json.Serialization;

namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>The stored text of a succeeded release summary or failure triage generation.</summary>
/// <param name="Kind"><c>release_summary</c> or <c>failure_triage</c>.</param>
/// <param name="Suggestion">Always true: a model wrote the text, it is not a finding.</param>
/// <param name="Statements">The cited statements.</param>
/// <param name="Facts">The numbered facts the model was given.</param>
/// <param name="Decision">The stored release decision the summary read; null for a triage.</param>
/// <param name="Completeness">The stored completeness, never taken from the text.</param>
/// <param name="MissingEvidence">What the stored facts say is missing.</param>
/// <param name="Tests">The stored test counts.</param>
/// <param name="NewerEvidence">True when newer results exist than the ones the text was written from.</param>
public sealed record GenerationResultTextDto(
    string Kind,
    bool Suggestion,
    IReadOnlyList<GenerationResultStatementDto> Statements,
    IReadOnlyList<GenerationResultFactDto> Facts,
    string? Decision,
    string Completeness,
    IReadOnlyList<GenerationResultMissingEvidenceDto> MissingEvidence,
    GenerationResultTestsDto Tests,
    bool NewerEvidence);

/// <summary>One cited statement of a result text; also the form the statement is stored in.</summary>
/// <param name="Text">The statement.</param>
/// <param name="Citations">The numbers of the facts it rests on.</param>
/// <param name="Hypothesis">A triage observation's suggested kind of cause; it classifies nothing.</param>
/// <param name="NextCheck">What a developer could look at next; triage only.</param>
public sealed record GenerationResultStatementDto(
    string Text,
    IReadOnlyList<int> Citations,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Hypothesis = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? NextCheck = null);

/// <summary>One numbered stored fact; which members are present depends on <paramref name="Type"/>.</summary>
/// <param name="Number">The number a citation names, from 1.</param>
/// <param name="Type"><c>release</c>, <c>component</c>, <c>run</c> or <c>failed_case</c>.</param>
public sealed record GenerationResultFactDto(int Number, string Type)
{
    /// <summary>The release component of a component fact.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Component { get; init; }

    /// <summary>The status of a component or a failed case.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Status { get; init; }

    /// <summary>A stored decision.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Decision { get; init; }

    /// <summary>A stored completeness.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Completeness { get; init; }

    /// <summary>The reason codes of a decision.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Reasons { get; init; }

    /// <summary>The codes of what is missing.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Missing { get; init; }

    /// <summary>Test counts.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GenerationResultTestsDto? Tests { get; init; }

    /// <summary>How many components the release has.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ComponentsTotal { get; init; }

    /// <summary>How many components the facts list.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ComponentsListed { get; init; }

    /// <summary>The frozen evidence revision of a run fact.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? EvidenceRevision { get; init; }

    /// <summary>How many tests of the run failed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FailedTotal { get; init; }

    /// <summary>How many failed tests the facts list.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FailedListed { get; init; }

    /// <summary>The name of a failed test.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    /// <summary>How many attempts a failed test had.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Attempts { get; init; }

    /// <summary>The redacted error text of a failed test.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ErrorText { get; init; }

    /// <summary>True when the error text was not sent because it could not be masked safely.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ErrorTextWithheld { get; init; }
}

/// <summary>One gap in the stored evidence.</summary>
/// <param name="Component">The release component, or null for the run or release as a whole.</param>
/// <param name="Codes">The codes of what is missing.</param>
public sealed record GenerationResultMissingEvidenceDto(string? Component, IReadOnlyList<string> Codes);

/// <summary>Test counts of the stored facts, by outcome.</summary>
public sealed record GenerationResultTestsDto(
    int Passed,
    int Failed,
    int TimedOut,
    int Error,
    int Blocked,
    int Skipped,
    int Flaky,
    int Unknown,
    int NoResult);
