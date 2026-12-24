namespace Evidgate.Modules.Authoring.Domain;

/// <summary>The vocabulary and pure rules of a version-pinned requirement link and of its coverage view (migration 0138).</summary>
internal static class RequirementLinkRules
{
    /// <summary>The case is named by a link of its own.</summary>
    internal const string PathDirect = "direct";

    /// <summary>The case is reached only because its checklist item is linked.</summary>
    internal const string PathViaItem = "via_item";

    /// <summary>The case is linked directly and through its item; it still counts once.</summary>
    internal const string PathBoth = "both";

    /// <summary>A closed manual run holds a result for the case; its latest result is given alongside.</summary>
    internal const string ResultRecorded = "recorded";

    /// <summary>No closed run holds a result for the case, so it counts as not executed, never as passed or skipped.</summary>
    internal const string ResultNotExecuted = "not_executed";

    /// <summary>The pin matches the requirement's head version.</summary>
    internal const string StateCurrent = "current";

    /// <summary>The pin is older than the head; derived from the versions, never stored.</summary>
    internal const string StateRequirementChanged = "requirement_changed";

    /// <summary>The state of a target: <c>requirement_changed</c> exactly when it is stale.</summary>
    /// <param name="stale">The link's pin is older than the head.</param>
    internal static string StateOf(bool stale) => stale ? StateRequirementChanged : StateCurrent;

    /// <summary>The most pinned targets one coverage answer lists; the counts always cover every link.</summary>
    internal const int MaximumListedTargets = 500;

    /// <summary>True when exactly one of the two targets is named, the same rule as the table's CHECK.</summary>
    internal static bool HasExactlyOneTarget(Guid? checklistItemId, Guid? manualTestCaseId) =>
        checklistItemId.HasValue != manualTestCaseId.HasValue;

    /// <summary>How a case reached the requirement, from its direct link and its item's link.</summary>
    /// <param name="direct">A link names the case itself.</param>
    /// <param name="viaItem">A link names the case's checklist item.</param>
    internal static string PathOf(bool direct, bool viaItem) =>
        direct && viaItem ? PathBoth : direct ? PathDirect : PathViaItem;
}
