using System.Text.Json;
using static Evidgate.Modules.Authoring.Application.Reports.Rendering.ReportPayloadReader;
using static Evidgate.Modules.Authoring.Application.Reports.Rendering.ReportColumnLabels;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

internal static partial class ReportDocumentMapper
{
    private static List<ReportBlock> MapTraceability(JsonElement data, string language)
    {
        var labels = Child(data, "labels");
        var counts = Child(data, "counts");
        var blocks = new List<ReportBlock>();
        AddScopeNote(blocks, data);
        blocks.Add(KeyValues(
            (Text(labels, "requirements"), Cell(counts, "requirements")),
            (Text(labels, "covered"), Cell(counts, "covered_requirements")),
            (Text(labels, "uncovered_requirements"), Cell(counts, "uncovered_requirements")),
            (Text(labels, "cases"), Cell(counts, "cases")),
            (Text(labels, "unlinked_cases"), Cell(counts, "unlinked_cases")),
            (Text(labels, "stale_links"), Cell(counts, "stale_links"))));
        AddRequirementRows(blocks, data, labels, language);
        AddCaseRows(blocks, data, labels, language);
        AddUncoveredRequirements(blocks, data, labels, language);
        AddUnlinkedCases(blocks, data, labels);
        AddStaleLinks(blocks, data, labels, language);
        return blocks;
    }

    private static void AddRequirementRows(List<ReportBlock> blocks, JsonElement data, JsonElement labels, string language)
    {
        blocks.Add(new ReportHeading(Text(labels, "requirements")));
        var rows = Objects(data, "requirement_rows").Select(row => (IReadOnlyList<string>)new List<string>
        {
            RequirementText(Child(row, "requirement")),
            RequirementVersion(Child(row, "requirement")),
            Value(language, StatusSet, Cell(row, "status")),
            Joined(row, "cases", CodeText),
            Joined(row, "items", item => Cell(item, "title")),
            Joined(row, "stale_cases", CodeText),
        });
        blocks.Add(Table(
            [
                Text(labels, "requirements"),
                Header(language, "version_no"),
                Header(language, "status"),
                Text(labels, "cases"),
                Header(language, "checklist_items"),
                Header(language, "stale_cases"),
            ],
            rows));
    }

    private static void AddCaseRows(List<ReportBlock> blocks, JsonElement data, JsonElement labels, string language)
    {
        blocks.Add(new ReportHeading(Text(labels, "cases")));
        var rows = Objects(data, "case_rows").Select(row => new List<string>
        {
            CaseText(Child(row, "case")),
            Value(language, StatusSet, Cell(row, "status")),
            Joined(row, "requirements", RequirementRef),
            Joined(row, "stale_requirements", RequirementRef),
        });
        blocks.Add(Table(
            [Text(labels, "cases"), Header(language, "status"), Text(labels, "requirements"), Header(language, "stale_requirements")],
            rows));
    }

    private static void AddUncoveredRequirements(List<ReportBlock> blocks, JsonElement data, JsonElement labels, string language)
    {
        blocks.Add(new ReportHeading(Text(labels, "uncovered_requirements")));
        var rows = Objects(data, "uncovered_requirements").Select(row => (IReadOnlyList<string>)new List<string>
        {
            RequirementText(Child(row, "requirement")),
            RequirementVersion(Child(row, "requirement")),
            Value(language, StaleFlagSet, Cell(row, "has_stale_link")),
        });
        blocks.Add(Table(
            [Text(labels, "requirements"), Header(language, "version_no"), Header(language, "has_stale_link")],
            rows));
    }

    private static void AddUnlinkedCases(List<ReportBlock> blocks, JsonElement data, JsonElement labels)
    {
        blocks.Add(new ReportHeading(Text(labels, "unlinked_cases")));
        var rows = Objects(data, "unlinked_cases").Select(testCase => new List<string> { CaseText(testCase) });
        blocks.Add(Table([Text(labels, "cases")], rows));
    }

    private static void AddStaleLinks(List<ReportBlock> blocks, JsonElement data, JsonElement labels, string language)
    {
        blocks.Add(new ReportHeading(Text(labels, "stale_links")));
        blocks.Add(new ReportParagraph(Text(labels, "stale_note")));
        var rows = Objects(data, "stale_links").Select(row => new List<string>
        {
            RequirementRef(Child(row, "requirement")),
            Cell(row, "pinned_version_no"),
            Cell(row, "current_version_no"),
            Optional(row, "case", CaseText),
            Optional(row, "item", item => Cell(item, "title")),
        });
        blocks.Add(Table(
            [
                Text(labels, "requirements"),
                Text(labels, "pinned_version"),
                Text(labels, "current_version"),
                Text(labels, "cases"),
                Header(language, "item"),
            ],
            rows));
    }

    private static List<ReportBlock> MapExecution(JsonElement data, string language)
    {
        var blocks = new List<ReportBlock>();
        AddReleaseDecision(blocks, Child(data, "release_decision"));
        AddManualResults(blocks, Child(data, "manual"), language);
        return blocks;
    }

    private static void AddReleaseDecision(List<ReportBlock> blocks, JsonElement decision)
    {
        blocks.Add(new ReportHeading(Text(decision, "label")));
        switch (Text(decision, "state"))
        {
            case "recorded":
                blocks.Add(new ReportParagraph(Text(decision, "decision")));
                AddDecisionId(blocks, decision);
                blocks.Add(Table(
                    [Text(decision, "reasons_label")],
                    Strings(decision, "reasons").Select(reason => new List<string> { reason })));
                break;
            case "absent":
            case "not_applicable":
                blocks.Add(new ReportParagraph(Text(decision, "note")));
                break;
            default:
                throw Malformed("release_decision.state");
        }
    }

    // A stored decision carries its id only in newer snapshots; an older snapshot renders exactly as before.
    private static void AddDecisionId(List<ReportBlock> blocks, JsonElement decision)
    {
        if (OptionalText(decision, "decision_id") is { } id)
        {
            blocks.Add(KeyValues((Text(decision, "decision_id_label"), id)));
        }
    }

    private static void AddManualResults(List<ReportBlock> blocks, JsonElement manual, string language)
    {
        blocks.Add(new ReportHeading(Text(manual, "label")));
        switch (Text(manual, "state"))
        {
            case "none":
                blocks.Add(new ReportParagraph(Text(manual, "note")));
                break;
            case "recorded":
                blocks.Add(ManualCounts(manual, language));
                break;
            default:
                throw Malformed("manual.state");
        }
    }

    // The counts run over every manual status, including not-executed, so the total reconciles with the rows.
    private static ReportTable ManualCounts(JsonElement manual, string language)
    {
        var rows = new List<IReadOnlyList<string>> { new List<string> { Header(language, "total_cases"), Cell(manual, "total_cases") } };
        rows.AddRange(Objects(manual, "counts").Select(count => (IReadOnlyList<string>)new List<string>
        {
            Cell(count, "label"),
            Cell(count, "count"),
        }));
        return new ReportTable([], rows);
    }
}
