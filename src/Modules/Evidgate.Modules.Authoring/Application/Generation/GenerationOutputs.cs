using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>A validated answer: checklist items, test cases or cited statements, never more than one kind.</summary>
/// <param name="Items">The checklist drafts of a checklist run, else empty.</param>
/// <param name="Cases">The case drafts of a test-case run, else empty.</param>
internal sealed record GenerationOutput(
    IReadOnlyList<ChecklistDraftItem> Items,
    IReadOnlyList<TestCaseDraftItem> Cases)
{
    /// <summary>The statements of a release summary or failure triage run, else empty; they are never drafts.</summary>
    internal IReadOnlyList<ResultTextStatement> Statements { get; init; } = [];

    /// <summary>How many drafts the answer makes.</summary>
    internal int Count => Items.Count + Cases.Count;

    /// <summary>
    /// Parses one answer by action, for a paid call and for a stored one alike; null when it is refused.
    /// </summary>
    /// <param name="spec">The run's action and output kind.</param>
    /// <param name="schemas">The compiled contract schemas.</param>
    /// <param name="content">The raw answer.</param>
    /// <param name="requested">The checklist items the answer's test cases sit under.</param>
    /// <param name="targets">The rows a rebuild or translate started from, in record order.</param>
    /// <param name="criteria">The project's priority criteria.</param>
    /// <param name="records">The records sent first; for a result text run they are its numbered facts.</param>
    internal static GenerationOutput? Parse(
        GenerationActionSpec spec,
        ContractSchemaSet schemas,
        string? content,
        IReadOnlyList<Guid> requested,
        IReadOnlyList<GenerationTarget> targets,
        AiSettingsPriorityCriteria criteria,
        IReadOnlyList<AuthoringLlmInput> records)
    {
        if (spec.IsResultText)
        {
            return ResultTextOutput.Parse(schemas, spec.OutputSchemaVersion, content, records) is { } statements
                ? new GenerationOutput([], []) { Statements = statements }
                : null;
        }

        var parsed = ParseByKind(spec, schemas, content, requested, criteria);
        if (parsed is null || (spec.MaxCases is { } max && parsed.Cases.Count > max))
        {
            return null;
        }

        return !spec.IsTargeted ? parsed : parsed.Matched(spec.Action, targets);
    }

    private static GenerationOutput? ParseByKind(
        GenerationActionSpec spec,
        ContractSchemaSet schemas,
        string? content,
        IReadOnlyList<Guid> requested,
        AiSettingsPriorityCriteria criteria)
    {
        if (string.Equals(spec.OutputKind, GenerationActionSpec.TestCaseAction, StringComparison.Ordinal))
        {
            var translation = string.Equals(spec.Action, GenerationActionSpec.TranslateAction, StringComparison.Ordinal);
            return TestCaseGenerationOutput.Parse(schemas, content, requested, criteria, translation) is { } cases
                ? new GenerationOutput([], cases)
                : null;
        }

        return ChecklistGenerationOutput.Parse(schemas, content, criteria, spec.OutputSchemaVersion) is { } items
            ? new GenerationOutput(items, [])
            : null;
    }

    // One entry per target, in order. A translation also keeps the structure and the priority of its source.
    private GenerationOutput? Matched(string action, IReadOnlyList<GenerationTarget> targets)
    {
        if (Count != targets.Count
            || Cases.Where((draft, index) => draft.ChecklistItemId != targets[index].ParentId).Any())
        {
            return null;
        }

        if (!string.Equals(action, GenerationActionSpec.TranslateAction, StringComparison.Ordinal))
        {
            return this;
        }

        var kept = Items.Count > 0
            ? Items.Select((item, index) => GenerationTranslationStructure.Keeps(targets[index], item)).All(ok => ok)
            : Cases.Select((draft, index) => GenerationTranslationStructure.Keeps(targets[index], draft)).All(ok => ok);
        return kept
            ? new GenerationOutput(
                [.. Items.Select((item, index) => item with { Priority = targets[index].Priority, PriorityFlagged = false })],
                [.. Cases.Select((draft, index) => draft with { Priority = targets[index].Priority, PriorityFlagged = false })])
            : null;
    }
}
