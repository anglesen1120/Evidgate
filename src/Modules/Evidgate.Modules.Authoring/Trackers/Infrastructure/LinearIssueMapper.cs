using System.Text.Json;
using Evidgate.Modules.Authoring.Trackers.Application;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// Turns one Linear issue node into an <see cref="ImportedIssue"/>. Linear has no issue types, so the kind comes from the
/// labels; a node of the wrong shape is refused as a whole rather than half imported.
/// </summary>
internal static class LinearIssueMapper
{
    private const int MaxIdLength = 128;
    private const int MaxKeyLength = 64;
    private const int MaxTitleCodePoints = 200;
    private const int MaxUrlLength = 2_048;
    private const string DefaultBugLabel = "bug";

    /// <summary>Maps <paramref name="node"/>; false when the node is not the expected shape.</summary>
    /// <param name="node">One element of <c>data.issues.nodes</c>.</param>
    /// <param name="bugLabel">The caller's bug label, or null for "bug".</param>
    /// <param name="issue">The mapped issue when the result is true.</param>
    internal static bool TryMap(JsonElement node, string? bugLabel, out ImportedIssue? issue)
    {
        issue = null;
        if (node.ValueKind != JsonValueKind.Object
            || Text(node, "id", MaxIdLength) is not { Length: > 0 } id
            || Text(node, "identifier", MaxKeyLength) is not { Length: > 0 } key
            || !node.TryGetProperty("title", out var rawTitle) || rawTitle.ValueKind != JsonValueKind.String
            || !Labels(node, out var labels))
        {
            return false;
        }

        var description = OptionalString(node, "description", out var descriptionOk);
        if (!descriptionOk || !ParentId(node, out var parent))
        {
            return false;
        }

        var kind = Classify(labels, bugLabel);
        var title = TrackerImportText.Normalize(rawTitle.GetString(), MaxTitleCodePoints);
        if (title.Length == 0)
        {
            title = key;
        }

        string body;
        var criteria = new List<string>();
        if (kind == TrackerItemKind.Story)
        {
            var parts = LinearMarkdown.Split(description);
            body = parts.Body;
            criteria.AddRange(parts.Criteria);
            if (!SubIssueCriteria(node, criteria))
            {
                return false;
            }
        }
        else
        {
            body = LinearMarkdown.Plain(description, LinearMarkdown.MaxBodyCodePoints);
        }

        issue = new ImportedIssue(id, key, kind, title, body, DisplayUrl(node), parent, criteria, OpenState(node));
        return true;
    }

    // A state type is a closed vocabulary: completed, canceled and duplicate are closed; triage, backlog, unstarted and
    // started are open; anything else (or a missing state) leaves the status unknown.
    private static bool? OpenState(JsonElement node)
    {
        if (!node.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.Object
            || !state.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return type.GetString() switch
        {
            "completed" or "canceled" or "duplicate" => false,
            "triage" or "backlog" or "unstarted" or "started" => true,
            _ => null,
        };
    }

    private static TrackerItemKind Classify(HashSet<string> labels, string? bugLabel)
    {
        var bug = string.IsNullOrWhiteSpace(bugLabel) ? DefaultBugLabel : bugLabel.Trim();
        if (labels.Contains("story") || labels.Contains("user story"))
        {
            return TrackerItemKind.Story;
        }

        if (labels.Contains("epic"))
        {
            return TrackerItemKind.Epic;
        }

        return labels.Contains(bug) ? TrackerItemKind.Bug : TrackerItemKind.Other;
    }

    private static bool Labels(JsonElement node, out HashSet<string> labels)
    {
        labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!node.TryGetProperty("labels", out var container) || container.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (!Nodes(container, out var items))
        {
            return false;
        }

        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Text(item, "name", 200) is not { } name)
            {
                return false;
            }

            labels.Add(name.Trim());
        }

        return true;
    }

    // Each sub-issue the query selected by label is one criterion: its title, then its description when it has one.
    private static bool SubIssueCriteria(JsonElement node, List<string> criteria)
    {
        if (!node.TryGetProperty("children", out var container) || container.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (!Nodes(container, out var items))
        {
            return false;
        }

        foreach (var child in items.EnumerateArray())
        {
            if (child.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var title = Text(child, "title", int.MaxValue);
            var description = OptionalString(child, "description", out var ok);
            if (title is null || !ok)
            {
                return false;
            }

            var text = LinearMarkdown.Plain(
                string.IsNullOrWhiteSpace(description) ? title : title + "\n" + description,
                LinearMarkdown.MaxCriterionCodePoints);
            if (text.Length > 0 && criteria.Count < LinearMarkdown.MaxCriteria)
            {
                criteria.Add(text);
            }
        }

        return true;
    }

    private static bool Nodes(JsonElement container, out JsonElement items)
    {
        items = default;
        return container.ValueKind == JsonValueKind.Object
            && container.TryGetProperty("nodes", out items)
            && items.ValueKind == JsonValueKind.Array
            && items.GetArrayLength() <= LinearQueries.PageSize;
    }

    private static bool ParentId(JsonElement node, out string? parent)
    {
        parent = null;
        if (!node.TryGetProperty("parent", out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        parent = value.ValueKind == JsonValueKind.Object ? Text(value, "id", MaxIdLength) : null;
        return parent is { Length: > 0 };
    }

    // The link is for display only and is never requested; anything but an https linear.app address is dropped.
    private static string? DisplayUrl(JsonElement node)
    {
        var raw = Text(node, "url", MaxUrlLength);
        return raw is not null
            && Uri.TryCreate(raw, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.UserInfo.Length == 0
            && uri.IsDefaultPort
            && string.Equals(uri.Host, "linear.app", StringComparison.OrdinalIgnoreCase)
                ? uri.AbsoluteUri
                : null;
    }

    private static string? Text(JsonElement element, string name, int maxLength) =>
        element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && value.GetString() is { } text
        && text.Length <= maxLength
            ? text
            : null;

    private static string? OptionalString(JsonElement element, string name, out bool ok)
    {
        ok = true;
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        ok = value.ValueKind == JsonValueKind.String;
        return ok ? value.GetString() : null;
    }
}
