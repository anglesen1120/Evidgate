using System.Text.Json;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Application.Reports.Sections;
using static Evidgate.Modules.Authoring.Application.Reports.Rendering.ReportPayloadReader;
using static Evidgate.Modules.Authoring.Application.Reports.Rendering.ReportColumnLabels;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Maps a stored report snapshot onto the neutral document the renderers consume. Labels and free text come from the
/// snapshot unchanged: the renderers never translate and never interpret user text.
/// </summary>
internal static partial class ReportDocumentMapper
{
    internal static ReportDocument Map(JsonElement payload)
    {
        var root = AsObject(payload, "payload");
        ValidateSchema(root);
        var language = Text(root, "language");
        if (language is not ("en" or "vi"))
        {
            throw Malformed("language");
        }

        var sections = Objects(root, "sections").Select(section => MapSection(section, language)).ToList();
        if (sections.Count == 0)
        {
            // A stored snapshot with no sections has nothing to render; all three formats refuse it the same way.
            throw Malformed("sections");
        }

        return new ReportDocument(language, sections);
    }

    private static void ValidateSchema(JsonElement root)
    {
        if (Int(root, "schema_version") != TestReportLimits.SchemaVersion)
        {
            throw new ReportRenderException("unsupported_schema", "the snapshot schema version is not supported");
        }
    }

    // The id is checked before the title is read, so an unknown section never reaches its data.
    private static ReportDocumentSection MapSection(JsonElement section, string language)
    {
        var id = Text(section, "id");
        Func<JsonElement, List<ReportBlock>> build = id switch
        {
            ReportSectionIds.TestPlan => data => MapTestPlan(data, language),
            ReportSectionIds.TestCases => data => MapTestCases(data, language),
            ReportSectionIds.Traceability => data => MapTraceability(data, language),
            ReportSectionIds.Execution => data => MapExecution(data, language),
            ReportSectionIds.AutomatedResults => data => MapAutomatedResults(data),
            _ => throw new ReportRenderException("unknown_section", "the snapshot holds a section this renderer does not know"),
        };
        var data = Child(section, "data");
        return new ReportDocumentSection(id, Text(data, "title"), build(data));
    }

    private static List<ReportBlock> MapTestPlan(JsonElement data, string language)
    {
        var blocks = new List<ReportBlock>();
        var scope = Child(data, "scope");
        blocks.Add(new ReportHeading(Text(scope, "label")));
        blocks.Add(new ReportParagraph(Text(scope, "kind_label")));
        blocks.Add(Table([Header(language, "id"), Header(language, "title")], Objects(scope, "selected").Select(s => Cells(s, "id", "title"))));
        AddScopeNote(blocks, data);

        var requirements = Child(data, "requirements");
        blocks.Add(new ReportHeading(Text(requirements, "label")));
        blocks.Add(Table(
            [Header(language, "kind"), Header(language, "ref"), Header(language, "title"), Header(language, "version_no")],
            Objects(requirements, "items").Select(r => new List<string>
            {
                Value(language, KindSet, Cell(r, "kind")),
                Cell(r, "ref"),
                Cell(r, "title"),
                Cell(r, "version_no"),
            })));

        var priorities = Child(data, "priorities");
        blocks.Add(new ReportHeading(Text(priorities, "label")));
        blocks.Add(Table(
            [Header(language, "priority"), Header(language, "checklist_items"), Header(language, "cases")],
            Objects(priorities, "items").Select(p => new List<string>
            {
                Value(language, PrioritySet, Cell(p, "priority")),
                Cell(p, "checklist_items"),
                Cell(p, "cases"),
            })));

        AddNote(blocks, Child(data, "strategy"));
        AddNote(blocks, Child(data, "environment"));
        return blocks;
    }

    // Only a release snapshot carries the note; a snapshot from before it renders without one.
    private static void AddScopeNote(List<ReportBlock> blocks, JsonElement data)
    {
        if (OptionalText(data, "scope_note") is { } note)
        {
            blocks.Add(new ReportParagraph(note));
        }
    }

    // A note section shows its text, or the snapshot's empty note when the text is absent.
    private static void AddNote(List<ReportBlock> blocks, JsonElement section)
    {
        blocks.Add(new ReportHeading(Text(section, "label")));
        blocks.Add(new ReportParagraph(NullableText(section, "text") ?? Text(section, "empty_note")));
    }

    private static List<ReportBlock> MapTestCases(JsonElement data, string language)
    {
        var labels = Child(data, "labels");
        var blocks = new List<ReportBlock>();
        foreach (var group in Objects(data, "groups"))
        {
            blocks.Add(new ReportHeading(Text(group, "feature_title")));
            var path = NullableText(group, "feature_path");
            if (path is not null)
            {
                blocks.Add(new ReportParagraph(path));
            }

            foreach (var testCase in Objects(group, "cases"))
            {
                blocks.AddRange(MapCase(testCase, labels, language));
            }
        }

        return blocks;
    }

    private static List<ReportBlock> MapCase(JsonElement testCase, JsonElement labels, string language)
    {
        var steps = Objects(testCase, "steps").Select(s => Cells(s, "no", "action", "data", "expected"));
        var stepColumns = new[] { Text(labels, "step"), Text(labels, "action"), Text(labels, "data"), Text(labels, "expected") };
        return
        [
            new ReportHeading($"{Cell(testCase, "code")} {Cell(testCase, "title")}"),
            KeyValues(
                (Header(language, "priority"), Value(language, PrioritySet, Cell(testCase, "priority"))),
                (Header(language, "state"), Value(language, StateSet, Cell(testCase, "state"))),
                (Header(language, "version_no"), Cell(testCase, "version_no")),
                (Header(language, "description"), Cell(testCase, "description")),
                (Text(labels, "precondition"), Cell(testCase, "precondition"))),
            Table(stepColumns, steps),
            RequirementTable(language, Text(labels, "linked_requirements"), "version_no", Objects(testCase, "requirements")),
            RequirementTable(language, Text(labels, "stale_requirements"), "current_version_no", Objects(testCase, "stale_requirements")),
            .. BugBlocks(testCase, labels, language),
        ];
    }

    // Absent in every payload built before tracker links: a stored snapshot without open_bugs renders as it did.
    private static List<ReportBlock> BugBlocks(JsonElement testCase, JsonElement labels, string language)
    {
        if (!testCase.TryGetProperty("open_bugs", out var bugs) || bugs.ValueKind != JsonValueKind.Array || bugs.GetArrayLength() == 0)
        {
            return [];
        }

        var rows = Objects(testCase, "open_bugs").Select(bug => new List<string>
        {
            Cell(bug, "key"),
            bug.TryGetProperty("status_unknown", out _) ? $"{Cell(bug, "title")} ({Text(labels, "bug_status_unknown")})" : Cell(bug, "title"),
            Cell(bug, "url"),
        });
        return
        [
            new ReportHeading(Text(labels, "open_bugs")),
            Table([Header(language, "ref"), Header(language, "title"), Header(language, "url")], rows),
        ];
    }

    // A stale link is pinned to an older version, so its table shows the requirement's current head version under its own header.
    private static ReportTable RequirementTable(string language, string header, string versionKey, IEnumerable<JsonElement> requirements) =>
        Table(
            [header, Header(language, versionKey)],
            requirements.Select(r => new List<string> { RequirementText(r), RequirementVersion(r) }));

    // Joined into one cell: the ref alone (title only without a ref) makes the spreadsheet cell limit unlikely, not impossible.
    private static string RequirementRef(JsonElement requirement) =>
        NullableText(requirement, "ref") ?? Cell(requirement, "title");

    // The ref identifies the requirement and the title names it; without a ref the title stands alone.
    private static string RequirementText(JsonElement requirement) =>
        NullableText(requirement, "ref") is { } reference
            ? $"{reference} {Cell(requirement, "title")}"
            : Cell(requirement, "title");

    // A snapshot that carries no version for a requirement leaves the version cell empty rather than failing.
    private static string RequirementVersion(JsonElement requirement) =>
        requirement.TryGetProperty("version_no", out var version) && version.ValueKind == JsonValueKind.Number
            ? version.GetRawText()
            : string.Empty;

    private static string CaseText(JsonElement testCase) =>
        $"{Cell(testCase, "code")} {Cell(testCase, "title")}";

    private static string CodeText(JsonElement testCase) => Cell(testCase, "code");

    // A member a newer snapshot may add: absent or null gives null, a string its text, anything else is malformed.
    private static string? OptionalText(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => value.GetString(),
            _ => throw Malformed(name),
        };
    }

    private static string Joined(JsonElement row, string name, Func<JsonElement, string> text) =>
        string.Join(", ", Objects(row, name).Select(text));

    // An optional object renders as an empty cell when the snapshot holds null.
    private static string Optional(JsonElement row, string name, Func<JsonElement, string> text) =>
        Property(row, name).ValueKind == JsonValueKind.Null ? string.Empty : text(Child(row, name));

    private static JsonElement Child(JsonElement parent, string name) =>
        AsObject(Property(parent, name), name);

    private static List<string> Cells(JsonElement row, params string[] fields) =>
        fields.Select(field => Cell(row, field)).ToList();

    private static ReportTable Table(IReadOnlyList<string> columns, IEnumerable<IReadOnlyList<string>> rows) =>
        new(columns, rows.ToList());

    // A key/value table has no header row, so its columns are the pairs themselves.
    private static ReportTable KeyValues(params (string Key, string Value)[] pairs) =>
        new([], pairs.Select(pair => new List<string> { pair.Key, pair.Value }).ToList());
}
