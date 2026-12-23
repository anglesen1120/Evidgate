using System.Text.Json;
using Evidgate.Modules.Authoring.Contracts;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>
/// Reads the steps of a stored <c>manual_test_case.steps</c> document as the context route reports them: number, action
/// and expected only. The document was validated against <c>authoring-steps.v1</c> before it was stored; a row that no
/// longer parses answers an empty list instead of a server fault.
/// </summary>
internal static class ScriptCaseSteps
{
    /// <summary>The steps of the document, in stored order; an unparseable document answers an empty list.</summary>
    /// <param name="document">The row's <c>steps</c> text.</param>
    internal static IReadOnlyList<ScriptGenerationStepDto> Parse(string document)
    {
        var steps = new List<ScriptGenerationStepDto>();

        try
        {
            using var parsed = JsonDocument.Parse(document);

            if (parsed.RootElement.ValueKind != JsonValueKind.Object
                || !parsed.RootElement.TryGetProperty("steps", out var array)
                || array.ValueKind != JsonValueKind.Array)
            {
                return steps;
            }

            foreach (var step in array.EnumerateArray())
            {
                if (step.ValueKind != JsonValueKind.Object
                    || !step.TryGetProperty("no", out var no)
                    || no.ValueKind != JsonValueKind.Number
                    || !step.TryGetProperty("action", out var action)
                    || action.ValueKind != JsonValueKind.String
                    || !step.TryGetProperty("expected", out var expected)
                    || expected.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                steps.Add(new ScriptGenerationStepDto(no.GetInt32(), action.GetString()!, expected.GetString()!));
            }
        }
        catch (JsonException)
        {
            return [];
        }

        return steps;
    }
}
