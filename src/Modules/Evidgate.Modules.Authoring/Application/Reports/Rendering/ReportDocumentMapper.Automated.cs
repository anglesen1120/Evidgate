using System.Text.Json;
using static Evidgate.Modules.Authoring.Application.Reports.Rendering.ReportPayloadReader;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

internal static partial class ReportDocumentMapper
{
    // One component is a heading of its key, the component's own facts, then for a counted run its counts and one
    // table of every (requirement group, case) row; a component without a counted run has no counts and no table.
    private static List<ReportBlock> MapAutomatedResults(JsonElement data)
    {
        var blocks = new List<ReportBlock>();
        AddScopeNote(blocks, data);
        var labels = Child(data, "labels");
        foreach (var component in Objects(data, "components"))
        {
            AddComponent(blocks, component, labels);
        }

        return blocks;
    }

    private static void AddComponent(List<ReportBlock> blocks, JsonElement component, JsonElement labels)
    {
        blocks.Add(new ReportHeading(Cell(component, "key")));
        var run = Child(component, "run");
        var rows = ComponentRows(component, labels);
        switch (Text(run, "state"))
        {
            case "counted":
                rows.Add((Text(labels, "run"), Text(run, "run_id")));
                rows.Add((Text(labels, "revision"), Cell(run, "evidence_revision")));
                rows.Add((Text(labels, "decision"), Cell(run, "decision")));
                AddComponentReasons(rows, run, labels);
                blocks.Add(KeyValues([.. rows]));
                blocks.Add(ComponentCounts(component, labels));
                blocks.Add(ComponentCases(component, labels));
                break;
            case "none":
                rows.Add((Text(labels, "run"), Text(run, "note")));
                AddComponentReasons(rows, run, labels);
                blocks.Add(KeyValues([.. rows]));
                break;
            default:
                throw Malformed("run.state");
        }
    }

    // The key is always shown; the optional label and digest appear only when the snapshot holds one.
    private static List<(string Key, string Value)> ComponentRows(JsonElement component, JsonElement labels)
    {
        var rows = new List<(string Key, string Value)> { (Text(labels, "component"), Cell(component, "key")) };
        if (OptionalText(component, "label") is { } label)
        {
            rows.Add((Text(labels, "label"), label));
        }

        if (OptionalText(component, "digest") is { } digest)
        {
            rows.Add((Text(labels, "digest"), digest));
        }

        return rows;
    }

    // Reasons are already display text in the snapshot ("words (code)"); one cell holds them all.
    private static void AddComponentReasons(List<(string Key, string Value)> rows, JsonElement run, JsonElement labels)
    {
        var reasons = Strings(run, "reasons");
        if (reasons.Count > 0)
        {
            rows.Add((Text(labels, "reasons"), string.Join("; ", reasons)));
        }
    }

    // The total plus every outcome in the snapshot's count order, zeros included, so the rows reconcile with the total.
    private static ReportTable ComponentCounts(JsonElement component, JsonElement labels)
    {
        var rows = new List<IReadOnlyList<string>>
        {
            new List<string> { Text(labels, "total_cases"), Cell(component, "total_cases") },
        };
        rows.AddRange(Objects(component, "counts").Select(count => (IReadOnlyList<string>)new List<string>
        {
            Cell(count, "label"),
            Cell(count, "count"),
        }));
        return new ReportTable([], rows);
    }

    // A group with no requirement carries its own label; a requirement cell is its ref and title, or the title alone.
    private static ReportTable ComponentCases(JsonElement component, JsonElement labels)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var group in Objects(component, "groups"))
        {
            var requirement = group.TryGetProperty("requirement", out var value) && value.ValueKind != JsonValueKind.Null
                ? RequirementText(AsObject(value, "requirement"))
                : Text(group, "label");
            foreach (var testCase in Objects(group, "cases"))
            {
                rows.Add(new List<string> { requirement, Cell(testCase, "name"), Cell(testCase, "outcome_label") });
            }
        }

        return new ReportTable([Text(labels, "requirement"), Text(labels, "case"), Text(labels, "outcome")], rows);
    }
}
