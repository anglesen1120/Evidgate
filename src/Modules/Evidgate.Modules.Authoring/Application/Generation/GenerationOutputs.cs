using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>A validated answer: checklist items or test cases, never both.</summary>
/// <param name="Items">The checklist drafts of a checklist run, else empty.</param>
/// <param name="Cases">The case drafts of a test-case run, else empty.</param>
internal sealed record GenerationOutput(
    IReadOnlyList<ChecklistDraftItem> Items,
    IReadOnlyList<TestCaseDraftItem> Cases)
{
    /// <summary>How many drafts the answer makes.</summary>
    internal int Count => Items.Count + Cases.Count;

    /// <summary>
    /// Parses one answer by action, for a paid call and for a stored one alike; null when it is refused.
    /// </summary>
    /// <param name="action">The run's action.</param>
    /// <param name="schemas">The compiled contract schemas.</param>
    /// <param name="content">The raw answer.</param>
    /// <param name="requested">The checklist items a test-case run asked about.</param>
    /// <param name="criteria">The project's priority criteria.</param>
    internal static GenerationOutput? Parse(
        string action,
        ContractSchemaSet schemas,
        string? content,
        IReadOnlyList<Guid> requested,
        AiSettingsPriorityCriteria criteria)
    {
        if (string.Equals(action, GenerationActionSpec.TestCaseAction, StringComparison.Ordinal))
        {
            return TestCaseGenerationOutput.Parse(schemas, content, requested, criteria) is { } cases
                ? new GenerationOutput([], cases)
                : null;
        }

        return ChecklistGenerationOutput.Parse(schemas, content, criteria) is { } items
            ? new GenerationOutput(items, [])
            : null;
    }
}
