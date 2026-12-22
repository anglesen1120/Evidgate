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
/// <param name="ChecklistItemIds">The items test cases are asked for; empty for a checklist.</param>
internal sealed record GenerationSource(
    IReadOnlyList<Guid> IntakeIds,
    string InputRefsJson,
    string InputHash,
    IReadOnlyList<AuthoringLlmInput> Records,
    IReadOnlyList<AuthoringLlmInput> Target,
    int InputCodePoints,
    int ScopeItems,
    Guid? NodeId,
    IReadOnlyList<Guid> ChecklistItemIds);
