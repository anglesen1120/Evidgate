using System.Text.Json.Nodes;
using Evidgate.Modules.Authoring.Trackers.Application;

namespace Evidgate.Modules.Authoring.Application.Reports.Sections;

/// <summary>
/// The test cases with their steps, data and expected results, grouped by the feature their checklist item belongs to.
/// Each case also names the requirements it is linked to, current and stale apart, so a reader sees coverage per case.
/// </summary>
internal sealed class TestCasesSectionBuilder : IReportSectionBuilder
{
    public string SectionId => ReportSectionIds.TestCases;

    public JsonNode Build(ReportSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var reportLabels = ReportLabels.For(source.Request.Language);
        var matrix = TraceabilityMatrix.For(source);
        var features = new FeatureTree(source.Nodes);
        var featureOfItem = source.Items.ToDictionary(item => item.Id, item => item.FeatureNodeId);

        var groups = matrix.Cases
            .GroupBy(testCase => featureOfItem.TryGetValue(testCase.ChecklistItemId, out var feature) && features.Has(feature) ? feature : Guid.Empty)
            .OrderBy(group => group.Key == Guid.Empty)
            .ThenBy(group => features.Path(group.Key), StringComparer.Ordinal)
            .ThenBy(group => group.Key)
            .ToList();
        var bugs = BugsOf(source);

        var labels = new JsonObject
        {
            ["precondition"] = reportLabels.Precondition,
            ["step"] = reportLabels.Step,
            ["action"] = reportLabels.Action,
            ["data"] = reportLabels.Data,
            ["expected"] = reportLabels.Expected,
            ["linked_requirements"] = reportLabels.LinkedRequirements,
            ["stale_requirements"] = reportLabels.StaleRequirements,
        };
        if (groups.Any(group => group.Any(testCase => bugs.ContainsKey(testCase.Id))))
        {
            // Emitted only when some case shows a bug, so a report with no linked bug keeps its earlier bytes.
            labels["open_bugs"] = reportLabels.OpenBugs;
            if (bugs.Values.Any(list => list.Any(bug => bug.ContainsKey("status_unknown"))))
            {
                labels["bug_status_unknown"] = reportLabels.BugStatusUnknown;
            }
        }

        return new JsonObject
        {
            ["title"] = reportLabels.CasesTitle,
            ["labels"] = labels,
            ["groups"] = ReportJson.Array(groups.Select(group => (JsonNode?)Group(group.Key, group, features, matrix, reportLabels, bugs))),
        };
    }

    // One entry per (case, item), ordered as read; a duplicate id or a case outside the report is dropped here too.
    private static Dictionary<Guid, List<JsonObject>> BugsOf(ReportSource source)
    {
        var byCase = new Dictionary<Guid, List<JsonObject>>();
        var seen = new HashSet<(Guid Case, Guid Item)>();
        foreach (var bug in source.Bugs)
        {
            if (!seen.Add((bug.CaseId, bug.ItemId)))
            {
                continue;
            }

            if (!byCase.TryGetValue(bug.CaseId, out var list))
            {
                byCase[bug.CaseId] = list = [];
            }

            var entry = new JsonObject
            {
                ["key"] = bug.Key,
                ["title"] = bug.Title ?? bug.Key,
                ["url"] = TrackerDisplayUrl.For(bug.Provider, bug.Url),
            };
            if (bug.IsOpen is null)
            {
                entry["status_unknown"] = true;
            }

            list.Add(entry);
        }

        return byCase;
    }

    private static JsonObject Group(
        Guid feature,
        IEnumerable<ReportCase> cases,
        FeatureTree features,
        TraceabilityMatrix matrix,
        ReportLabels labels,
        Dictionary<Guid, List<JsonObject>> bugs) => new()
        {
            ["feature_id"] = feature == Guid.Empty ? null : feature.ToString("D"),
            ["feature_title"] = feature == Guid.Empty ? labels.NoFeature : features.Title(feature),
            ["feature_path"] = feature == Guid.Empty ? null : features.Path(feature),
            ["cases"] = ReportJson.Array(cases.Select(testCase => (JsonNode?)Case(testCase, matrix, bugs))),
        };

    private static JsonObject Case(ReportCase testCase, TraceabilityMatrix matrix, Dictionary<Guid, List<JsonObject>> bugs)
    {
        var row = ReportJson.CaseRef(testCase);
        row["description"] = testCase.Description;
        row["precondition"] = testCase.Precondition;
        row["priority"] = testCase.Priority;
        row["state"] = testCase.State;
        row["version_no"] = testCase.VersionNo;
        row["steps"] = ReportJson.Steps(testCase.Steps);
        row["requirements"] = ReportJson.Array(matrix.RequirementsOf(testCase, stale: false).Select(requirement => (JsonNode?)ReportJson.RequirementRef(requirement)));
        row["stale_requirements"] = ReportJson.Array(matrix.RequirementsOf(testCase, stale: true).Select(requirement => (JsonNode?)ReportJson.RequirementRef(requirement)));
        if (bugs.TryGetValue(testCase.Id, out var openBugs))
        {
            // The member stays absent without bugs: a report with no links must build the same bytes as before.
            row["open_bugs"] = ReportJson.Array(openBugs.Select(bug => (JsonNode?)bug.DeepClone()));
        }

        return row;
    }

    /// <summary>The feature nodes by id with their title and the path of titles above them; a parent loop stops at the node it returns to.</summary>
    private sealed class FeatureTree
    {
        private readonly Dictionary<Guid, ReportNode> _nodes;
        private readonly Dictionary<Guid, string> _paths = [];

        internal FeatureTree(IEnumerable<ReportNode> nodes) => _nodes = nodes.ToDictionary(node => node.Id);

        internal bool Has(Guid id) => _nodes.ContainsKey(id);

        internal string Title(Guid id) => _nodes[id].Title;

        internal string Path(Guid id)
        {
            if (id == Guid.Empty || !_nodes.ContainsKey(id))
            {
                return string.Empty;
            }

            if (_paths.TryGetValue(id, out var known))
            {
                return known;
            }

            var titles = new List<string>();
            var seen = new HashSet<Guid>();
            for (Guid? at = id; at is { } current && _nodes.TryGetValue(current, out var node) && seen.Add(current); at = node.ParentId)
            {
                titles.Add(node.Title);
            }

            titles.Reverse();
            return _paths[id] = string.Join(" / ", titles);
        }
    }
}
