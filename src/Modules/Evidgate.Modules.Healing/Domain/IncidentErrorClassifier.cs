using System.Text.RegularExpressions;

namespace Evidgate.Modules.Healing.Domain;

/// <summary>
/// The closed failure classes an incident carries, derived from the cleaned first error line plus the failed
/// locator's optional match and action. A locator member's <c>match</c> is used only when its action agrees with the
/// action or matcher the line names, so a stale member can never turn an unrelated failure into a missing locator.
/// </summary>
internal static partial class IncidentErrorClassifier
{
    internal const string LocatorNotFound = "locator_not_found";
    internal const string StrictModeViolation = "strict_mode_violation";
    internal const string AssertionMismatch = "assertion_mismatch";
    internal const string Timeout = "timeout";
    internal const string Navigation = "navigation";
    internal const string PageClosed = "page_closed";
    internal const string Other = "other";

    private static readonly string[] ClosedPhrases =
    [
        "Target page, context or browser has been closed",
        "browser has been closed",
        "Target closed",
        "Page crashed",
        "Target crashed",
    ];

    [GeneratedRegex(@"\b(?:page|frame)\.(?:goto|reload|goBack|goForward|waitForURL|waitForNavigation|waitForLoadState|setContent):",
        RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NavigationCall();

    [GeneratedRegex(@"\bexpect\((?<subject>locator|page)\)(?<negated>\.not)?\.(?<matcher>[A-Za-z][A-Za-z0-9]*)\([^\n]*\)\s+failed\b",
        RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ExpectFailure();

    [GeneratedRegex(@"\b(?<kind>locator|page|frame|elementHandle)\.(?<action>[A-Za-z][A-Za-z0-9]*):\s*(?:Timeout \d+ms exceeded|Test timeout of \d+ms exceeded)",
        RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ActionTimeout();

    [GeneratedRegex(@"\bTest timeout of \d+ms exceeded\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TestTimeout();

    /// <summary>
    /// Classifies one failure. <paramref name="match"/> is <c>none</c>, <c>one</c> or <c>many</c> when certain, else
    /// null; <paramref name="action"/> is the locator's validated action or matcher when present.
    /// </summary>
    internal static string Classify(string? firstLine, string? match, string? action)
    {
        var line = firstLine?.Trim() ?? string.Empty;
        if (line.Length == 0)
        {
            return Other;
        }

        if (ClosedPhrases.Any(phrase => line.Contains(phrase, StringComparison.Ordinal)))
        {
            return PageClosed;
        }

        if (line.Contains("strict mode violation", StringComparison.Ordinal))
        {
            return StrictModeViolation;
        }

        if (NavigationCall().IsMatch(line)
            || line.Contains("net::ERR_", StringComparison.Ordinal)
            || line.Contains("NS_ERROR_", StringComparison.Ordinal))
        {
            return Navigation;
        }

        var expect = ExpectFailure().Match(line);
        if (expect.Success)
        {
            return ClassifyExpect(expect, match, action);
        }

        if (line.Contains("expect(received)", StringComparison.Ordinal))
        {
            return AssertionMismatch;
        }

        var timeout = ActionTimeout().Match(line);
        if (timeout.Success || TestTimeout().IsMatch(line))
        {
            var named = timeout.Success ? timeout.Groups["action"].Value : null;
            var consistent = named is null || string.Equals(named, action, StringComparison.Ordinal);
            return consistent && match == "none" ? LocatorNotFound : Timeout;
        }

        return line.Contains("TimeoutError", StringComparison.Ordinal) ? Timeout : Other;
    }

    private static string ClassifyExpect(Match expect, string? match, string? action)
    {
        var subject = expect.Groups["subject"].Value;
        var negated = expect.Groups["negated"].Success;
        var matcher = expect.Groups["matcher"].Value;
        var consistent = string.Equals(matcher, action, StringComparison.Ordinal);
        var resolved = consistent ? match : null;

        if (resolved == "many" && !string.Equals(matcher, "toHaveCount", StringComparison.Ordinal))
        {
            return StrictModeViolation;
        }

        if (resolved == "none"
            && !negated
            && string.Equals(subject, "locator", StringComparison.Ordinal)
            && matcher is not ("toHaveCount" or "toBeHidden"))
        {
            return LocatorNotFound;
        }

        return AssertionMismatch;
    }
}
