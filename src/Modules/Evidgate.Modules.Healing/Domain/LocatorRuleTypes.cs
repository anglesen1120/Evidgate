namespace Evidgate.Modules.Healing.Domain;

/// <summary>One element of the failed page's masked outline. The name is untrusted text.</summary>
internal sealed record OutlineNode(string Role, string? Name);

/// <summary>
/// The page outline the rules read. <see cref="AtFailure"/> is true when it is the whole document the failed locator
/// searched; false when it was written as the test ended, which may be a later state, so nothing from it is proven
/// unique. An element's subtree is no outline at all.
/// </summary>
internal sealed record LocatorOutline(bool AtFailure, bool Truncated, IReadOnlyList<OutlineNode> Nodes);

/// <summary>What the rules decide from: the failed locator, its action, the outline and the script's history.</summary>
/// <param name="Old">The locator of the one script step that failed.</param>
/// <param name="Action">The failed action or matcher, or null.</param>
/// <param name="Outline">The page outline, or null when there is none.</param>
/// <param name="EarlierTestIds">Test ids the same step used in earlier approved revisions of the same manual case.</param>
internal sealed record LocatorRuleInput(
    PatchLocator Old,
    string? Action,
    LocatorOutline? Outline,
    IReadOnlyList<string> EarlierTestIds);

/// <summary>One proposed replacement.</summary>
/// <param name="New">The replacement locator.</param>
/// <param name="UniquenessProven">True only for a role locator with a single match in the outline at the failure.</param>
/// <param name="Confidence">0 to 1, three decimals; every unproven proposal is below every proven one.</param>
internal sealed record LocatorProposal(PatchLocator New, bool UniquenessProven, decimal Confidence);

/// <summary>Why the rules proposed nothing; a closed vocabulary, safe as a metric tag.</summary>
internal enum LocatorRefusal
{
    OutlineUnavailable,
    OutlineTruncated,
    OldLocatorPresent,
    NoCloseNode,
    AmbiguousNodes,
    HostileName,
}

/// <summary>The proposals, best first; <see cref="Refusal"/> is set only when the list is empty.</summary>
internal sealed record LocatorRuleResult(IReadOnlyList<LocatorProposal> Proposals, LocatorRefusal? Refusal);
