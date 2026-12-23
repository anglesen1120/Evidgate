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
