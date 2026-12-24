using Evidgate.Modules.Ingestion.Contracts;

namespace Evidgate.Modules.Healing.Domain;

/// <summary>The closed set of triage labels; the database stores these words.</summary>
internal static class IncidentLabels
{
    internal const string ProductDefect = "product_defect";
    internal const string TestDrift = "test_drift";
    internal const string Environment = "environment";
    internal const string DataIssue = "data_issue";
    internal const string Unknown = "unknown";

    internal static bool IsKnown(string? label) =>
        label is ProductDefect or TestDrift or Environment or DataIssue or Unknown;
}

/// <summary>Who gave a label, and which label may replace which.</summary>
internal static class IncidentLabelSources
{
    internal const string Rule = "rule";
    internal const string Model = "model";
    internal const string Human = "human";

    /// <summary>
    /// Whether a label from <paramref name="incoming"/> may replace the current one from <paramref name="current"/>: a
    /// person outranks a model, a model outranks a rule, and a source never replaces itself. The database refuses a
    /// human label replaced by anything else too.
    /// </summary>
    internal static bool MayReplace(string current, string incoming) => Rank(incoming) > Rank(current);

    private static int Rank(string source) => source switch
    {
        Rule => 1,
        Model => 2,
        Human => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "unknown label source"),
    };
}

/// <summary>One rule verdict: the label and the id of the table row that gave it.</summary>
internal readonly record struct IncidentTriageVerdict(string Label, string RuleId)
{
    /// <summary>The versioned rule id that evidence and audit carry.</summary>
    internal string Reference => IncidentTriageRules.Version + "/" + RuleId;
}

/// <summary>
/// The fixed rule table (docs/specs/triage-rules-v1.md): a total function of the captured error class and locator
/// action. The verdict is a hypothesis; nothing may act on it. A change to the table needs a new version.
/// </summary>
internal static class IncidentTriageRules
{
    internal const string Version = "tr1";

    // Calls a test makes to act on an element; a missing element there means the locator no longer finds it.
    private static readonly HashSet<string> UserActions = new(StringComparer.Ordinal)
    {
        "click", "dblclick", "tap", "fill", "press", "pressSequentially", "type", "check", "uncheck", "setChecked",
        "selectOption", "selectText", "setInputFiles", "hover", "focus", "blur", "clear", "dragTo",
        "scrollIntoViewIfNeeded",
    };

    internal static IncidentTriageVerdict Evaluate(string? errorClass, string? locatorAction) => errorClass switch
    {
        IncidentErrorClassifier.StrictModeViolation => new(IncidentLabels.TestDrift, "strict_mode"),
        IncidentErrorClassifier.LocatorNotFound => MissingLocator(locatorAction),
        IncidentErrorClassifier.AssertionMismatch => new(IncidentLabels.ProductDefect, "assertion_mismatch"),
        IncidentErrorClassifier.Navigation => new(IncidentLabels.Environment, "navigation"),
        _ => new(IncidentLabels.Unknown, "no_rule"),
    };

    // Under an assertion the element may be missing because the product did not show it, so that stays unknown.
    private static IncidentTriageVerdict MissingLocator(string? action)
    {
        if (action is not null && UserActions.Contains(action))
        {
            return new(IncidentLabels.TestDrift, "locator_missing_on_action");
        }

        return IsAssertion(action)
            ? new(IncidentLabels.Unknown, "locator_missing_on_assertion")
            : new(IncidentLabels.Unknown, "locator_missing_unclear");
    }

    private static bool IsAssertion(string? action) =>
        action is not null
        && action.StartsWith("to", StringComparison.Ordinal)
        && FailedLocator.Actions.Contains(action);
}
