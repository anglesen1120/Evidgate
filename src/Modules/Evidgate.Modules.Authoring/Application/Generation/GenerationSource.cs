using System.Globalization;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>The project data one run sends, and the identity of it that the generation row stores.</summary>
/// <param name="IntakeIds">The intakes the run reads; empty for a run over checklist items.</param>
/// <param name="InputRefsJson">The input references stored on the row.</param>
/// <param name="InputHash">The digest of <paramref name="InputRefsJson"/>, one part of the cache key.</param>
/// <param name="Records">The records sent before the settings and the role profile.</param>
/// <param name="Target">The records sent after them.</param>
/// <param name="InputCodePoints">Size of the input, for the routing threshold.</param>
/// <param name="ScopeItems">Number of items the run covers, for the routing threshold.</param>
/// <param name="NodeId">The node checklist drafts sit under; null for test cases.</param>
/// <param name="ChecklistItemIds">The items the answer's test cases sit under; empty for checklist output.</param>
internal sealed record GenerationSource(
    IReadOnlyList<Guid> IntakeIds,
    string InputRefsJson,
    string InputHash,
    IReadOnlyList<AuthoringLlmInput> Records,
    IReadOnlyList<AuthoringLlmInput> Target,
    int InputCodePoints,
    int ScopeItems,
    Guid? NodeId,
    IReadOnlyList<Guid> ChecklistItemIds)
{
    /// <summary>The rows a rebuild or translate starts from, in record order; empty for the other actions.</summary>
    internal IReadOnlyList<GenerationTarget> Targets { get; init; } = [];

    /// <summary>
    /// The pinned requirement versions of a checklist run, in label order (<see cref="GenerationRequirementLabels"/>);
    /// empty when the run reads none.
    /// </summary>
    internal IReadOnlyList<Guid> RequirementVersionIds { get; init; } = [];

    /// <summary>The tracker bug a regression run reads, or null.</summary>
    internal Guid? BugId { get; init; }

    /// <summary>
    /// The numbered facts of a result text run as one JSON document, record i being <c>fact:i</c> of
    /// <see cref="Records"/>; null for a run that writes drafts.
    /// </summary>
    internal string? FactsJson { get; init; }
}

/// <summary>
/// The short names the model is given for the requirements of one run: the first pinned version is <c>R1</c>. Stored
/// answers and output references name these, never ids.
/// </summary>
internal static class GenerationRequirementLabels
{
    /// <summary>The label of the pin at <paramref name="index"/>, from 0.</summary>
    internal static string Label(int index) => string.Create(CultureInfo.InvariantCulture, $"R{index + 1}");

    /// <summary>The pin index of a label of a run with <paramref name="count"/> pins; false for any other text.</summary>
    internal static bool TryIndex(string? label, int count, out int index)
    {
        for (index = 0; index < count; index++)
        {
            if (string.Equals(label, Label(index), StringComparison.Ordinal))
            {
                return true;
            }
        }

        index = -1;
        return false;
    }
}

/// <summary>One checklist item or case a rebuild or translate run starts from.</summary>
/// <param name="Id">The item or case id.</param>
/// <param name="ParentId">The feature node of an item, the checklist item of a case.</param>
/// <param name="Priority">The stored priority.</param>
/// <param name="Position">The position of an item under its node; 0 for a case.</param>
/// <param name="Title">The title.</param>
/// <param name="Description">The description, or null.</param>
/// <param name="Precondition">The precondition of a case, or null.</param>
/// <param name="StepsJson">The steps document of a case, or null for an item.</param>
/// <param name="OwnText">The row's own fields as the prompt sends them.</param>
internal sealed record GenerationTarget(
    Guid Id,
    Guid ParentId,
    string Priority,
    int Position,
    string Title,
    string? Description,
    string? Precondition,
    string? StepsJson,
    string OwnText);

/// <summary>Which rows a rebuild or translate names, as the request sends them and the generation row keeps them.</summary>
/// <param name="Action"><c>rebuild</c> or <c>translate</c>.</param>
/// <param name="Kind">The kind of every id.</param>
/// <param name="Ids">The distinct ids.</param>
/// <param name="ConfirmEdited">A rebuild may replace a draft a person edited.</param>
/// <param name="TargetLanguage">The language a translate writes in.</param>
internal sealed record GenerationTargetRequest(
    string Action,
    AuthoringEntityKind Kind,
    IReadOnlyList<Guid> Ids,
    bool ConfirmEdited,
    string? TargetLanguage);
