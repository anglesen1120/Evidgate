using System.Text.Json;
using Evidgate.Modules.Authoring.Contracts;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>
/// The stored documents of a result text and the response built from them. Decision, completeness, gaps and counts
/// come from the stored facts only: nothing the model wrote can set them.
/// </summary>
internal static class ResultTextDocuments
{
    private const string ReleaseFact = "release";
    private const string RunFact = "run";

    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>The statements document of the stored row.</summary>
    /// <param name="statements">Checked statements.</param>
    internal static string Statements(IReadOnlyList<ResultTextStatement> statements) =>
        JsonSerializer.Serialize(
            statements.Select(statement => new GenerationResultStatementDto(
                statement.Text, statement.Citations, statement.Hypothesis, statement.NextCheck)),
            Wire);

    /// <summary>The response member of one stored text.</summary>
    /// <param name="kind">The result text kind of the run.</param>
    /// <param name="statementsJson">The stored statements.</param>
    /// <param name="factsJson">The stored fact records, record i being fact i.</param>
    /// <param name="newerEvidence">Whether newer results exist than the facts were read from.</param>
    internal static GenerationResultTextDto ToDto(
        string kind,
        string statementsJson,
        string factsJson,
        bool newerEvidence)
    {
        using var document = JsonDocument.Parse(factsJson);
        var facts = Facts(document.RootElement);
        var summary = kind == GenerationActionSpec.ReleaseSummaryAction;

        // The first record of the run's own type carries the figures of the whole answer.
        var head = facts.First(fact => fact.Type == (summary ? ReleaseFact : RunFact));
        return new GenerationResultTextDto(
            kind,
            Suggestion: true,
            JsonSerializer.Deserialize<List<GenerationResultStatementDto>>(statementsJson, Wire)!,
            facts,
            summary ? head.Decision : null,
            head.Completeness!,
            [.. facts
                .Where(fact => fact.Missing is { Count: > 0 })
                .Select(fact => new GenerationResultMissingEvidenceDto(fact.Component, fact.Missing!)),
                .. UnlistedGaps(document.RootElement)],
            head.Tests!,
            newerEvidence);
    }

    private static List<GenerationResultFactDto> Facts(JsonElement document) =>
        [.. document.GetProperty("records").EnumerateArray()
            .Select((record, index) => record.Deserialize<GenerationResultFactDto>(Wire)! with { Number = index + 1 })];

    // The components beyond what one summary lists: no fact of the model's, but still missing.
    private static List<GenerationResultMissingEvidenceDto> UnlistedGaps(JsonElement document) =>
        document.TryGetProperty("unlisted_gaps", out var gaps)
            // Stored as fact members (`missing`), which the public row calls `codes`.
            ? [.. gaps.Deserialize<List<GenerationResultFactDto>>(Wire)!
                .Select(gap => new GenerationResultMissingEvidenceDto(gap.Component, gap.Missing!))]
            : [];
}
