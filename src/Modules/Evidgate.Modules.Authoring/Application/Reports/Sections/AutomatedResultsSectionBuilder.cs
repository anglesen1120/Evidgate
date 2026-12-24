using System.Text.Json.Nodes;

namespace Evidgate.Modules.Authoring.Application.Reports.Sections;

/// <summary>
/// What the counted run of each release component found: its run, revision and decision, the outcome counts over its
/// distinct cases, and its cases grouped by the current requirements of the manual cases they are linked to. A
/// component with no counted run says so and lists no cases; a missing decision never reads as a pass.
/// </summary>
internal sealed class AutomatedResultsSectionBuilder : IReportSectionBuilder
{
    private const int ShortDigestLength = 19;

    public string SectionId => ReportSectionIds.AutomatedResults;

    public JsonNode Build(ReportSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var labels = ReportLabels.For(source.Request.Language);
        var links = new CaseRequirements(source, TraceabilityMatrix.For(source));
        CountRows(source, links);

        var section = new JsonObject
        {
            ["title"] = labels.AutomatedResultsTitle,
            ["labels"] = Labels(labels),
            ["components"] = ReportJson.Array(source.Components.Select(component => (JsonNode?)Component(component, links, labels))),
        };
        ReportJson.AddScopeNote(section, source, labels);
        return section;
    }

    private static JsonObject Labels(ReportLabels labels) => new()
    {
        ["component"] = labels.Component,
        ["label"] = labels.Label,
        ["digest"] = labels.Digest,
        ["run"] = labels.Run,
        ["revision"] = labels.Revision,
        ["decision"] = labels.Decision,
        ["reasons"] = labels.Reasons,
        ["case"] = labels.CaseColumn,
        ["outcome"] = labels.OutcomeColumn,
        ["requirement"] = labels.RequirementColumn,
        ["total_cases"] = labels.TotalCases,
        ["not_linked"] = labels.NotLinked,
    };

    /// <summary>The (group, case) rows the source would show: one per requirement group each counted case belongs to, or one when it has none.</summary>
    /// <param name="source">The source the job read.</param>
    internal static long RowCount(ReportSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return CountRows(source, new CaseRequirements(source, TraceabilityMatrix.For(source)));
    }

    // Counted before any row exists, and refused at the first case that crosses the cap, so the requirement lists an
    // oversize source would expand to are never all held at once.
    private static long CountRows(ReportSource source, CaseRequirements links)
    {
        long rows = 0;
        foreach (var component in source.Components.Where(IsCounted))
        {
            foreach (var testCase in DistinctCases(component))
            {
                RequireKnownOutcome(testCase);
                rows += Math.Max(1, links.Of(testCase.CaseId).Count);
                if (rows > TestReportLimits.MaxTraceRows)
                {
                    throw new ReportBuildException(ReportBuildException.TooLarge, "the automated results expand to more rows than one report may hold");
                }
            }
        }

        return rows;
    }

    private static JsonObject Component(ReportAutomatedComponent component, CaseRequirements links, ReportLabels labels)
    {
        var counted = IsCounted(component);
        var cases = counted
            ? [.. DistinctCases(component).OrderBy(testCase => testCase.Name, StringComparer.Ordinal).ThenBy(testCase => testCase.CaseId)]
            : new List<ReportAutomatedCase>();

        return new JsonObject
        {
            ["key"] = component.Key,
            ["label"] = (JsonNode?)component.Label,
            ["digest"] = (JsonNode?)Shorten(component.Digest),
            ["run"] = Run(component, counted, labels),
            ["total_cases"] = cases.Count,
            ["counts"] = ReportJson.Array(ReportOutcomes.Ordered.Select(outcome => (JsonNode?)ReportJson.Counted(
                outcome,
                labels.Outcome(outcome),
                cases.Count(testCase => testCase.Outcome == outcome)))),
            ["groups"] = ReportJson.Array(Groups(cases, links, labels)),
        };
    }

    // A counted run needs both the run and the evidence revision the decision read; without either it was not counted.
    private static bool IsCounted(ReportAutomatedComponent component) =>
        component.RunId is not null && component.EvidenceRevision is not null;

    private static IEnumerable<ReportAutomatedCase> DistinctCases(ReportAutomatedComponent component) =>
        component.Cases.DistinctBy(testCase => testCase.CaseId);

    private static JsonObject Run(ReportAutomatedComponent component, bool counted, ReportLabels labels)
    {
        var reasons = ReportJson.Array(component.Reasons.Select(reason => (JsonNode?)labels.ReasonText(reason)));
        if (!counted)
        {
            return new JsonObject { ["state"] = "none", ["note"] = labels.NoRunDecision, ["reasons"] = reasons };
        }

        return new JsonObject
        {
            ["state"] = "counted",
            ["run_id"] = component.RunId!.Value.ToString("D"),
            ["evidence_revision"] = component.EvidenceRevision!.Value,
            ["decision"] = (JsonNode?)component.Decision,
            ["reasons"] = reasons,
        };
    }

    private static IEnumerable<JsonNode?> Groups(
        List<ReportAutomatedCase> cases,
        CaseRequirements links,
        ReportLabels labels)
    {
        var byRequirement = new Dictionary<Guid, (ReportRequirement Requirement, List<ReportAutomatedCase> Cases)>();
        var unlinked = new List<ReportAutomatedCase>();
        foreach (var testCase in cases)
        {
            var requirements = links.Of(testCase.CaseId);
            if (requirements.Count == 0)
            {
                unlinked.Add(testCase);
                continue;
            }

            foreach (var requirement in requirements)
            {
                if (!byRequirement.TryGetValue(requirement.Id, out var group))
                {
                    group = (requirement, []);
                    byRequirement[requirement.Id] = group;
                }

                group.Cases.Add(testCase);
            }
        }

        var ordered = ReportOrder.Requirements(byRequirement.Values.Select(group => group.Requirement));
        foreach (var requirement in ordered)
        {
            yield return Group(requirement, byRequirement[requirement.Id].Cases, labels);
        }

        // Cases with no current requirement come last, in one group of their own.
        if (unlinked.Count > 0)
        {
            yield return Group(null, unlinked, labels);
        }
    }

    private static JsonObject Group(ReportRequirement? requirement, List<ReportAutomatedCase> cases, ReportLabels labels)
    {
        var group = new JsonObject
        {
            ["requirement"] = requirement is null ? null : ReportJson.RequirementRef(requirement),
        };
        if (requirement is null)
        {
            group["label"] = labels.NotLinked;
        }

        group["count"] = cases.Count;
        group["cases"] = ReportJson.Array(cases.Select(testCase => (JsonNode?)new JsonObject
        {
            ["id"] = testCase.CaseId.ToString("D"),
            ["name"] = testCase.Name,
            ["outcome"] = testCase.Outcome,
            ["outcome_label"] = labels.Outcome(testCase.Outcome),
        }));
        return group;
    }

    private static void RequireKnownOutcome(ReportAutomatedCase testCase)
    {
        if (Array.IndexOf(ReportOutcomes.Ordered, testCase.Outcome) < 0)
        {
            throw new ReportBuildException(ReportBuildException.Failed, "an automated case has an unknown outcome");
        }
    }

    // No shared shortening helper serves reports; 19 characters keep the "sha256:" prefix and 12 hex characters.
    private static string? Shorten(string? digest) =>
        digest is null || digest.Length <= ShortDigestLength ? digest : digest[..ShortDigestLength];

    /// <summary>
    /// The current requirements of an automated case: the union, in display order, of the current (non-stale)
    /// requirements of every manual case it is linked to. Links to a manual case the source does not hold are ignored.
    /// </summary>
    private sealed class CaseRequirements
    {
        private readonly ILookup<Guid, ReportCaseLink> _links;
        private readonly Dictionary<Guid, ReportCase> _cases;
        private readonly TraceabilityMatrix _matrix;
        private readonly Dictionary<Guid, IReadOnlyList<ReportRequirement>> _found = [];

        internal CaseRequirements(ReportSource source, TraceabilityMatrix matrix)
        {
            _links = source.CaseLinks.ToLookup(link => link.TestCaseId);
            _cases = source.Cases.ToDictionary(testCase => testCase.Id);
            _matrix = matrix;
        }

        internal IReadOnlyList<ReportRequirement> Of(Guid caseId)
        {
            if (_found.TryGetValue(caseId, out var known))
            {
                return known;
            }

            var requirements = ReportOrder.Requirements(_links[caseId]
                .Select(link => _cases.GetValueOrDefault(link.ManualTestCaseId))
                .OfType<ReportCase>()
                .SelectMany(testCase => _matrix.RequirementsOf(testCase, stale: false))
                .DistinctBy(requirement => requirement.Id));
            _found[caseId] = requirements;
            return requirements;
        }
    }
}
