using System.Text;
using System.Text.Json;
using Evidgate.Modules.Authoring.Trackers.Application;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>Maps one Jira search hit to an <see cref="ImportedIssue"/>: kind, bounded plain text and acceptance criteria.</summary>
internal static class JiraIssueMapper
{
    internal const int MaxBodyCodePoints = 20_000;
    internal const int MaxTitleCodePoints = 200;
    internal const int MaxCriterionCodePoints = 2_000;
    internal const int MaxCriteriaPerIssue = 50;

    private const string CriteriaHeading = "acceptance criteria";

    /// <summary>The issue fields one search asks for; the acceptance field is added only when the caller chose one.</summary>
    /// <param name="acceptanceField">A validated custom field id, or null.</param>
    internal static string RequestedFields(string? acceptanceField) =>
        acceptanceField is null ? "summary,issuetype,parent,description,status" : $"summary,issuetype,parent,description,status,{acceptanceField}";

    /// <summary>
    /// The mapped issue, or null when the hit lacks a well-formed id, key or fields object. Only a story carries
    /// acceptance criteria; its criteria section leaves the body so the text is not stored twice.
    /// </summary>
    /// <param name="issue">One element of the search <c>issues</c> array.</param>
    /// <param name="acceptanceField">A validated custom field id, or null for the description section.</param>
    /// <param name="browseBase">The site's own https base (validated by the caller), or null for no display link.</param>
    internal static ImportedIssue? Map(JsonElement issue, string? acceptanceField, string? browseBase)
    {
        if (issue.ValueKind != JsonValueKind.Object
            || Text(issue, "id") is not { } id || !JiraShapes.IsIssueId(id)
            || Text(issue, "key") is not { } key || !JiraShapes.IsIssueKey(key)
            || !issue.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var kind = KindOf(fields);
        IReadOnlyList<AdfBlock> body = fields.TryGetProperty("description", out var description)
            ? JiraAdf.Blocks(description)
            : Array.Empty<AdfBlock>();
        var criteria = new List<string>();
        if (kind == TrackerItemKind.Story)
        {
            var (rest, section) = SplitCriteria(body);
            body = rest;
            // Clean the field before choosing it: an empty paragraph or blank text must fall back to the description.
            var custom = Clean(FieldCriteria(fields, acceptanceField) ?? []);
            criteria = custom.Count > 0 ? custom : Clean(section);
        }

        return new ImportedIssue(
            id,
            key,
            kind,
            Title(fields, key),
            TrackerImportText.Normalize(Render(body), MaxBodyCodePoints),
            browseBase is null ? null : $"{browseBase}/browse/{key}",
            kind == TrackerItemKind.Epic ? null : ParentId(fields),
            criteria,
            OpenState(fields));
    }

    // A status category is a closed vocabulary: done is closed; new and indeterminate are open; anything else (or a
    // missing status) leaves the status unknown.
    private static bool? OpenState(JsonElement fields)
    {
        if (!fields.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Object
            || !status.TryGetProperty("statusCategory", out var category) || category.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return Text(category, "key") switch
        {
            "done" => false,
            "new" or "indeterminate" => true,
            _ => null,
        };
    }

    private static TrackerItemKind KindOf(JsonElement fields)
    {
        if (!fields.TryGetProperty("issuetype", out var type) || type.ValueKind != JsonValueKind.Object)
        {
            return TrackerItemKind.Other;
        }

        var name = Text(type, "name")?.Trim();
        if (string.Equals(name, "story", StringComparison.OrdinalIgnoreCase))
        {
            return TrackerItemKind.Story;
        }

        if (string.Equals(name, "epic", StringComparison.OrdinalIgnoreCase))
        {
            return TrackerItemKind.Epic;
        }

        if (string.Equals(name, "bug", StringComparison.OrdinalIgnoreCase))
        {
            return TrackerItemKind.Bug;
        }

        // Level 1 is the epic level of a site whose epic type is renamed or translated.
        return type.TryGetProperty("hierarchyLevel", out var level)
            && level.ValueKind == JsonValueKind.Number
            && level.TryGetInt32(out var number)
            && number == 1
            ? TrackerItemKind.Epic
            : TrackerItemKind.Other;
    }

    private static string? ParentId(JsonElement fields) =>
        fields.TryGetProperty("parent", out var parent) && Text(parent, "id") is { } id && JiraShapes.IsIssueId(id) ? id : null;

    private static string Title(JsonElement fields, string key)
    {
        var raw = Text(fields, "summary");
        var title = TrackerImportText.Normalize(raw, MaxTitleCodePoints);
        title = CollapseSpace(title);
        return title.Length == 0 ? key : title;
    }

    // The description splits at the first "Acceptance criteria" heading (or bold line) and ends at the next one.
    private static (IReadOnlyList<AdfBlock> Body, List<string> Criteria) SplitCriteria(IReadOnlyList<AdfBlock> blocks)
    {
        var start = -1;
        for (var index = 0; index < blocks.Count && start < 0; index++)
        {
            if (IsHeader(blocks[index]) && IsCriteriaHeading(blocks[index].Text))
            {
                start = index;
            }
        }

        if (start < 0)
        {
            return (blocks, []);
        }

        var end = start + 1;
        while (end < blocks.Count && !IsHeader(blocks[end]))
        {
            end++;
        }

        var section = blocks.Skip(start + 1).Take(end - start - 1).ToList();
        var body = blocks.Take(start).Concat(blocks.Skip(end)).ToList();
        return (body, Entries(section));
    }

    private static bool IsHeader(AdfBlock block) => block.Kind is AdfBlockKind.Heading or AdfBlockKind.BoldLine;

    private static bool IsCriteriaHeading(string text) =>
        string.Equals(CollapseSpace(text).TrimEnd(':', ' '), CriteriaHeading, StringComparison.OrdinalIgnoreCase);

    // List items are the criteria when the section has any; otherwise each paragraph is one.
    private static List<string> Entries(List<AdfBlock> section)
    {
        var items = section.Where(block => block.Kind == AdfBlockKind.ListItem).Select(block => block.Text).ToList();
        return items.Count > 0
            ? items
            : section.Where(block => block.Kind == AdfBlockKind.Paragraph).Select(block => block.Text).ToList();
    }

    private static List<string>? FieldCriteria(JsonElement fields, string? acceptanceField)
    {
        if (acceptanceField is null || !fields.TryGetProperty(acceptanceField, out var value))
        {
            return null;
        }

        var blocks = JiraAdf.Blocks(value).Where(block => block.Kind != AdfBlockKind.Heading).ToList();
        var items = blocks.Where(block => block.Kind == AdfBlockKind.ListItem).Select(block => block.Text).ToList();
        return items.Count > 0 ? items : blocks.Select(block => block.Text).ToList();
    }

    private static List<string> Clean(IEnumerable<string> entries) =>
        entries
            .Select(entry => TrackerImportText.Normalize(entry, MaxCriterionCodePoints))
            .Where(entry => entry.Length > 0)
            .Take(MaxCriteriaPerIssue)
            .ToList();

    private static string Render(IReadOnlyList<AdfBlock> blocks)
    {
        var builder = new StringBuilder();
        AdfBlockKind? previous = null;
        foreach (var block in blocks)
        {
            if (previous is not null)
            {
                builder.Append(previous == AdfBlockKind.ListItem && block.Kind == AdfBlockKind.ListItem ? "\n" : "\n\n");
            }

            builder.Append(block.Kind == AdfBlockKind.ListItem ? "- " : string.Empty).Append(block.Text);
            previous = block.Kind;
        }

        return builder.ToString();
    }

    private static string CollapseSpace(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string? Text(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
