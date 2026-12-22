using System.Text.RegularExpressions;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// The exact shapes of the Jira values that reach a URL, a query or a requirement reference. Anything else is refused
/// before it is used, so a payload or a caller cannot smuggle a path segment or a JQL fragment.
/// </summary>
internal static partial class JiraShapes
{
    /// <summary>A cloud id as Atlassian issues it: a lower- or upper-case hexadecimal UUID.</summary>
    internal static bool IsCloudId(string? value) => value is not null && CloudId().IsMatch(value);

    /// <summary>A numeric issue id.</summary>
    internal static bool IsIssueId(string? value) => value is not null && IssueId().IsMatch(value);

    /// <summary>An issue key such as <c>DEMO-12</c>.</summary>
    internal static bool IsIssueKey(string? value) => value is not null && IssueKey().IsMatch(value);

    /// <summary>A project key such as <c>DEMO</c>.</summary>
    internal static bool IsProjectKey(string? value) => value is not null && ProjectKey().IsMatch(value);

    /// <summary>A custom field id such as <c>customfield_10042</c>.</summary>
    internal static bool IsCustomFieldId(string? value) => value is not null && CustomFieldId().IsMatch(value);

    [GeneratedRegex(@"\A[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex CloudId();

    [GeneratedRegex(@"\A[0-9]{1,19}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex IssueId();

    [GeneratedRegex(@"\A[A-Z][A-Z0-9_]{0,49}-[0-9]{1,10}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex IssueKey();

    [GeneratedRegex(@"\A[A-Z][A-Z0-9_]{0,49}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex ProjectKey();

    [GeneratedRegex(@"\Acustomfield_[0-9]{1,9}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex CustomFieldId();
}
