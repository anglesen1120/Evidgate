using System.Text.Json;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Application.Reports.Rendering;
using Evidgate.Modules.Authoring.Application.Reports.Sections;

namespace Tenancy.IntegrationTests;

internal static class ReportRenderFixtures
{
    internal const string HostileText = "=SUM(1+1)\n+1\n-1\n@A1\n\t=1\n\r=1\n<b>x</b><script>&amp;\u0001\u000b Tiếng Việt 😀";

    internal static JsonElement Payload(string language, bool hostile = false, bool execution = true)
    {
        var source = ReportSectionFixture.Source(language, ReportScopeKinds.Release);
        source = source with
        {
            Request = source.Request with { Strategy = "PINNED strategy sentinel", Environment = "PINNED environment sentinel" },
            ReleaseDecision = execution ? new ReportReleaseDecision("INCONCLUSIVE", [hostile ? HostileText : "manual_evidence_missing"]) : null,
            ManualResults = execution ? [new ReportManualResult(ReportSectionFixture.CurrentCase, "blocked")] : [],
        };
        if (hostile)
        {
            source = Hostile(source);
        }

        return Payload(source);
    }

    internal static ReportDocument Document(string language, bool hostile = false) =>
        ReportDocumentMapper.Map(Payload(language, hostile));

    internal static JsonElement Payload(ReportSource source)
    {
        var registry = new ReportSectionRegistry(
        [
            new TestPlanSectionBuilder(), new TestCasesSectionBuilder(),
            new TraceabilitySectionBuilder(), new ExecutionSectionBuilder(),
        ]);
        var snapshot = ReportSnapshotBuilder.Build(source, registry, CancellationToken.None);
        using var document = JsonDocument.Parse(snapshot.CanonicalPayload);
        return document.RootElement.Clone();
    }

    private static ReportSource Hostile(ReportSource source)
    {
        var steps = JsonSerializer.SerializeToElement(new
        {
            steps = new[] { new { no = 1, action = HostileText, data = "\t" + HostileText, expected = "\r" + HostileText } },
        });
        return source with
        {
            Request = source.Request with { Strategy = HostileText, Environment = "+" + HostileText },
            Nodes = [.. source.Nodes.Select(node => node with { Title = HostileText })],
            Items = [.. source.Items.Select(item => item with { Title = "+" + HostileText, Description = HostileText })],
            Cases = [.. source.Cases.Select(testCase => testCase with
            {
                Code = "@" + HostileText, Title = HostileText, Description = "-" + HostileText,
                Precondition = "+" + HostileText, Steps = steps,
            })],
            Requirements = [.. source.Requirements.Select(requirement => requirement with
            {
                Title = HostileText, ExternalRef = "-" + HostileText, Body = HostileText,
            })],
            Bugs = [new ReportBug(source.Cases[0].Id, ReportSectionFixture.Id(80), "linear", "@" + HostileText, HostileText, null, true)],
        };
    }
}
