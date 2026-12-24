using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Application.Reports.Sections;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The release report scope over a real PostgreSQL: the automated results of each component's counted run, the outcome
/// counts they come from, the stored release decision with its reasons, and the CI/hosted origin of the counted runs.
/// Every case drives create through the route, reads the queued task and runs the real build job.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ReleaseReportTests : IClassFixture<TenancyHostPool>
{
    private static readonly string[] AllOutcomes =
    [
        "passed", "failed", "timed_out", "error", "blocked", "skipped", "flaky", "unknown", "no_result",
    ];

    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ReleaseReportTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task AutomatedResults_MixedComponents_GroupsOutcomesAndDirectCountsAgree()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var tenant = ReportTenant.Of(world);
        var release = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-mixed", ["api", "web", "worker"]);
        var apiRun = await ReleaseReportSeed.SeedRunAsync(world, tenant, "api", 4, ["passed", "failed", "none", "flaky"]);
        var webRun = await ReleaseReportSeed.SeedRunAsync(
            world, tenant, "web", 5, ["timed_out", "error", "blocked", "skipped", "passed"]);

        var first = await world.CreateCaseAsync(world.Item, "Pay by saved card");
        var second = await world.CreateCaseAsync(world.OtherItem, "Order summary shows");
        var firstRequirement = await ReleaseReportSeed.SeedRequirementAsync(world, world.Project, "Pay with a saved card", first);
        var secondRequirement = await ReleaseReportSeed.SeedRequirementAsync(world, world.Project, "See the order summary", second);
        await ReleaseReportSeed.LinkAsync(world, world.Project, first, apiRun.CaseId(1));
        await ReleaseReportSeed.LinkAsync(world, world.Project, second, apiRun.CaseId(1));
        await SeedFailDecisionAsync(world, release, [Judged("api", apiRun, "PASS"), Judged("web", webRun, "FAIL", "component_failed"), StoredComponent.Missing("worker")]);

        var report = await ReleaseReportDriver.BuildAsync(world, release, ReleaseReportDriver.AutomatedSections);
        var data = report.AutomatedResults;
        data.GetProperty("title").GetString().ShouldBe("Automated results");
        data.GetProperty("scope_note").GetString().ShouldNotBeNullOrWhiteSpace();

        var api = Component(data, "api");
        api.GetProperty("label").GetString().ShouldBe("Release candidate");
        api.GetProperty("digest").GetString().ShouldBe("sha256:" + new string('0', 12));
        AssertRun(api, apiRun, "PASS", []);
        AssertMatchesDirect(api, await ReleaseReportSeed.DirectCountsAsync(world, apiRun.RunId), 4);

        var groups = api.GetProperty("groups").EnumerateArray().ToList();
        AssertRequirementGroup(GroupOf(groups, firstRequirement), firstRequirement, "Pay with a saved card", "api-00001", "passed");
        AssertRequirementGroup(GroupOf(groups, secondRequirement), secondRequirement, "See the order summary", "api-00001", "passed");
        var unlinked = groups.Single(group => group.GetProperty("requirement").ValueKind == JsonValueKind.Null);
        unlinked.GetProperty("count").GetInt32().ShouldBe(3);
        unlinked.GetProperty("label").GetString().ShouldBe("Not linked to a current requirement");
        var unlinkedOutcomes = Cases(unlinked).ToDictionary(item => item.GetProperty("name").GetString()!, item => item.GetProperty("outcome").GetString());
        unlinkedOutcomes.ShouldBe(new Dictionary<string, string?>
        {
            ["api-00002"] = "failed",
            ["api-00003"] = "no_result",
            ["api-00004"] = "flaky",
        });

        var web = Component(data, "web");
        AssertRun(web, webRun, "FAIL", ["component_failed"]);
        AssertMatchesDirect(web, await ReleaseReportSeed.DirectCountsAsync(world, webRun.RunId), 5);
        var outcomes = Cases(web.GetProperty("groups").EnumerateArray().Single()).ToList();
        outcomes.Select(item => item.GetProperty("outcome_label").GetString()).ShouldBe(
            ["Timed out", "Error", "Blocked", "Skipped", "Passed"]);
        for (var index = 0; index < outcomes.Count; index++)
        {
            var name = outcomes[index].GetProperty("name").GetString()!;
            outcomes[index].GetProperty("id").GetString().ShouldBe(
                webRun.CaseId(int.Parse(name[4..], CultureInfo.InvariantCulture)).ToString("D"));
        }

        var worker = Component(data, "worker");
        AssertNone(worker, ["component_run_unbound"]);
    }

    [Fact]
    public async Task AutomatedResults_CiAndHostedRuns_WithSameContent_GiveTheSameSection()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var tenant = ReportTenant.Of(world);
        var ciRelease = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-ci", ["api"]);
        var hostedRelease = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-hosted", ["api"]);
        var ciRun = await ReleaseReportSeed.SeedRunAsync(world, tenant, "e2e", 3, ["passed", "failed", "skipped"], ci: true);
        var hostedRun = await ReleaseReportSeed.SeedRunAsync(world, tenant, "e2e", 3, ["passed", "failed", "skipped"], ci: false);

        var manual = await world.CreateCaseAsync(world.Item, "Pay by card");
        var requirement = await ReleaseReportSeed.SeedRequirementAsync(world, world.Project, "Pay with a saved card", manual);
        await ReleaseReportSeed.LinkAsync(world, world.Project, manual, ciRun.CaseId(1));
        await ReleaseReportSeed.LinkAsync(world, world.Project, manual, hostedRun.CaseId(1));
        await ReleaseReportSeed.SeedDecisionAsync(
            world, ciRelease, await ReleaseReportSeed.SeedPolicyAsync(world, world.Project), "PASS", [], [Judged("api", ciRun, "PASS")], DateTimeOffset.UtcNow);
        await ReleaseReportSeed.SeedDecisionAsync(
            world, hostedRelease, await ReleaseReportSeed.SeedPolicyAsync(world, world.Project), "PASS", [], [Judged("api", hostedRun, "PASS")], DateTimeOffset.UtcNow);

        var ci = (await ReleaseReportDriver.BuildAsync(world, ciRelease, ReleaseReportDriver.AutomatedSections)).AutomatedResults;
        var hosted = (await ReleaseReportDriver.BuildAsync(world, hostedRelease, ReleaseReportDriver.AutomatedSections)).AutomatedResults;

        (await world.ScalarAsync<string>($"select ci_run_ref::text from public.run where org_id = '{world.Org:D}' and id = '{ciRun.RunId:D}'"))
            .ShouldContain("github");
        (await world.ScalarAsync<string>($"select coalesce(ci_run_ref::text, 'none') from public.run where org_id = '{world.Org:D}' and id = '{hostedRun.RunId:D}'"))
            .ShouldBe("none");
        Component(ci, "api").GetProperty("run").GetProperty("run_id").GetString().ShouldBe(ciRun.RunId.ToString("D"));
        Component(hosted, "api").GetProperty("run").GetProperty("run_id").GetString().ShouldBe(hostedRun.RunId.ToString("D"));

        Normalized(ci, ciRun).ShouldBe(Normalized(hosted, hostedRun));
        GroupOf([.. Component(ci, "api").GetProperty("groups").EnumerateArray()], requirement).GetProperty("count").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Decision_PassFailAndInconclusive_ShowTheirReasons()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var run = await ReleaseReportSeed.SeedRunAsync(world, ReportTenant.Of(world), "case", 2, ["passed", "failed"]);
        (string Name, string Decision, string RunDecision, string[] Reasons, string[] RunReasons)[] scenarios =
        [
            ("v-pass", "PASS", "PASS", [], []),
            ("v-fail", "FAIL", "FAIL", ["component_failed"], ["component_failed"]),
            ("v-inconclusive", "INCONCLUSIVE", "INCONCLUSIVE", ["component_inconclusive"], ["component_inconclusive"]),
        ];

        foreach (var scenario in scenarios)
        {
            var (report, decisionId) = await BuildDecisionAsync(
                world, scenario.Name, ["api"], [Judged("api", run, scenario.RunDecision, [.. scenario.RunReasons])], scenario.Decision, scenario.Reasons);
            var execution = report.Section(ReportSectionIds.Execution).GetProperty("release_decision");
            execution.GetProperty("state").GetString().ShouldBe("recorded");
            execution.GetProperty("decision").GetString().ShouldBe(scenario.Decision);
            execution.GetProperty("decision_id").GetString().ShouldBe(decisionId.ToString("D"));
            AssertReasonTexts(execution.GetProperty("reasons"), scenario.Reasons);

            var api = Component(report.AutomatedResults, "api");
            api.GetProperty("run").GetProperty("decision").GetString().ShouldBe(scenario.RunDecision);
            AssertReasonTexts(api.GetProperty("run").GetProperty("reasons"), scenario.RunReasons);
        }
    }

    [Fact]
    public async Task Decision_Absent_IgnoresComponentsAndNothingReadsAsPassed()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var release = await ReleaseReportSeed.SeedReleaseAsync(world, ReportTenant.Of(world), "v-pending", ["api", "web"]);

        var report = await ReleaseReportDriver.BuildAsync(world, release, ReleaseReportDriver.ExecutionAndAutomatedSections);
        var execution = report.Section(ReportSectionIds.Execution).GetProperty("release_decision");
        execution.GetProperty("state").GetString().ShouldBe("absent");
        execution.TryGetProperty("decision", out _).ShouldBeFalse();
        execution.GetProperty("note").GetString().ShouldNotBeNullOrWhiteSpace();

        foreach (var key in new[] { "api", "web" })
        {
            var component = Component(report.AutomatedResults, key);
            AssertNone(component, []);
            component.GetProperty("run").TryGetProperty("decision", out _).ShouldBeFalse();
            component.GetProperty("counts").EnumerateArray().Single(row => row.GetProperty("key").GetString() == "passed")
                .GetProperty("count").GetInt32().ShouldBe(0);
        }

        report.AutomatedResults.GetProperty("components").EnumerateArray()
            .ShouldAllBe(component => component.GetProperty("run").GetProperty("state").GetString() == "none");
    }

    [Fact]
    public async Task Decision_ManualOnly_ShowsManualReasonsAndNoComponentCases()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        string[] reasons = ["manual_case_not_passed", "manual_case_not_executed"];
        var (report, decisionId) = await BuildDecisionAsync(
            world, "v-manual", ["api"], [StoredComponent.Missing("api")], "INCONCLUSIVE", reasons, manual: true);

        var execution = report.Section(ReportSectionIds.Execution).GetProperty("release_decision");
        execution.GetProperty("state").GetString().ShouldBe("recorded");
        execution.GetProperty("decision").GetString().ShouldBe("INCONCLUSIVE");
        execution.GetProperty("decision_id").GetString().ShouldBe(decisionId.ToString("D"));
        AssertReasonTexts(execution.GetProperty("reasons"), reasons);
        AssertNone(Component(report.AutomatedResults, "api"), ["component_run_unbound"]);
    }

    [Fact]
    public async Task Decision_AutomatedAndManual_ShowsBothSetsOfReasons()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var run = await ReleaseReportSeed.SeedRunAsync(world, ReportTenant.Of(world), "case", 1, ["failed"]);
        string[] reasons = ["component_failed", "manual_case_not_passed"];
        var (report, _) = await BuildDecisionAsync(
            world, "v-mixed", ["api"], [Judged("api", run, "FAIL", "component_failed")], "FAIL", reasons, manual: true);

        var execution = report.Section(ReportSectionIds.Execution).GetProperty("release_decision");
        execution.GetProperty("state").GetString().ShouldBe("recorded");
        execution.GetProperty("decision").GetString().ShouldBe("FAIL");
        AssertReasonTexts(execution.GetProperty("reasons"), reasons);

        var api = Component(report.AutomatedResults, "api");
        AssertRun(api, run, "FAIL", ["component_failed"]);
        AssertMatchesDirect(api, await ReleaseReportSeed.DirectCountsAsync(world, run.RunId), 1);
        AssertReasonTexts(api.GetProperty("run").GetProperty("reasons"), ["component_failed"]);
    }

    [Fact]
    public async Task AutomatedResults_SiblingProjectLinkRunAndDecision_NeverAppear()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var tenant = ReportTenant.Of(world);
        var siblingTenant = ReportTenant.SiblingOf(world);
        var release = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-own", ["api", "web"]);
        var ownRun = await ReleaseReportSeed.SeedRunAsync(world, tenant, "own", 2, ["passed", "failed"]);
        var siblingRun = await ReleaseReportSeed.SeedRunAsync(world, siblingTenant, "sib", 2, ["failed", "passed"]);

        var ownManual = await world.CreateCaseAsync(world.Item, "Own manual case");
        var ownRequirement = await ReleaseReportSeed.SeedRequirementAsync(world, world.Project, "Own requirement", ownManual);
        await ReleaseReportSeed.LinkAsync(world, world.Project, ownManual, ownRun.CaseId(1));
        await ReleaseReportSeed.SeedRequirementAsync(world, world.SiblingProject, "Sibling requirement", world.SiblingCase);
        await ReleaseReportSeed.LinkAsync(world, world.SiblingProject, world.SiblingCase, siblingRun.CaseId(1));

        var ownPolicy = await ReleaseReportSeed.SeedPolicyAsync(world, world.Project);
        var t0 = DateTimeOffset.UtcNow;
        var ownDecision = await ReleaseReportSeed.SeedDecisionAsync(
            world, release, ownPolicy, "PASS", [], [Judged("api", ownRun, "PASS"), Judged("web", siblingRun, "PASS")], t0);
        var siblingPolicy = await ReleaseReportSeed.SeedPolicyAsync(world, world.SiblingProject);
        await ReleaseReportSeed.SeedDecisionAsync(
            world, release, siblingPolicy, "FAIL", ["component_failed"], [Judged("api", siblingRun, "FAIL", "component_failed")], t0.AddMinutes(1));

        var report = await ReleaseReportDriver.BuildAsync(world, release, ReleaseReportDriver.ExecutionAndAutomatedSections);
        var data = report.AutomatedResults;
        var execution = report.Section(ReportSectionIds.Execution).GetProperty("release_decision");
        execution.GetProperty("decision").GetString().ShouldBe("PASS");
        execution.GetProperty("decision_id").GetString().ShouldBe(ownDecision.ToString("D"));

        var api = Component(data, "api");
        var groups = api.GetProperty("groups").EnumerateArray().ToList();
        AssertRequirementGroup(GroupOf(groups, ownRequirement), ownRequirement, "Own requirement", "own-00001", "passed");
        var unlinked = groups.Single(group => group.GetProperty("requirement").ValueKind == JsonValueKind.Null);
        Cases(unlinked).Select(item => item.GetProperty("name").GetString()).ShouldBe(["own-00002"]);

        var web = Component(data, "web");
        web.GetProperty("run").GetProperty("state").GetString().ShouldBe("counted");
        web.GetProperty("run").GetProperty("run_id").GetString().ShouldBe(siblingRun.RunId.ToString("D"));
        web.GetProperty("total_cases").GetInt32().ShouldBe(0);
        Counts(web).Values.ShouldAllBe(count => count == 0);
        web.GetProperty("groups").GetArrayLength().ShouldBe(0);

        var text = report.Payload.GetRawText();
        foreach (var siblingName in Enumerable.Range(1, siblingRun.Cases).Select(siblingRun.Name))
        {
            text.ShouldNotContain(siblingName);
        }

        text.ShouldNotContain("Sibling requirement");
        text.ShouldNotContain("Sibling story");
    }

    private static StoredComponent Judged(string key, SeededRun run, string decision, params string[] reasons) =>
        StoredComponent.Judged(key, run, decision, reasons);

    private static async Task SeedFailDecisionAsync(ManualRunWorld world, Guid release, IReadOnlyList<StoredComponent> components)
    {
        var policy = await ReleaseReportSeed.SeedPolicyAsync(world, world.Project);
        await ReleaseReportSeed.SeedDecisionAsync(
            world, release, policy, "FAIL", ["component_failed"], components, DateTimeOffset.UtcNow);
    }

    private static async Task<(BuiltReport Report, Guid DecisionId)> BuildDecisionAsync(
        ManualRunWorld world,
        string name,
        string[] components,
        IReadOnlyList<StoredComponent> evaluations,
        string decision,
        string[] reasons,
        bool manual = false)
    {
        var release = await ReleaseReportSeed.SeedReleaseAsync(world, ReportTenant.Of(world), name, components);
        var policy = await ReleaseReportSeed.SeedPolicyAsync(world, world.Project);
        var decisionId = await ReleaseReportSeed.SeedDecisionAsync(
            world, release, policy, decision, reasons, evaluations, DateTimeOffset.UtcNow, manual);
        return (await ReleaseReportDriver.BuildAsync(world, release, ReleaseReportDriver.ExecutionAndAutomatedSections), decisionId);
    }

    private static JsonElement Component(JsonElement data, string key) =>
        data.GetProperty("components").EnumerateArray().Single(component => component.GetProperty("key").GetString() == key);

    private static Dictionary<string, long> Counts(JsonElement component) =>
        component.GetProperty("counts").EnumerateArray().ToDictionary(
            row => row.GetProperty("key").GetString()!, row => row.GetProperty("count").GetInt64());

    private static void AssertMatchesDirect(JsonElement component, Dictionary<string, long> direct, int total)
    {
        component.GetProperty("total_cases").GetInt32().ShouldBe(total);
        direct.Values.Sum().ShouldBe(total);
        var counts = Counts(component);
        counts.Keys.Order().ShouldBe(AllOutcomes.Order());
        counts.Values.Sum().ShouldBe(total);
        foreach (var (key, count) in counts)
        {
            count.ShouldBe(direct.GetValueOrDefault(key), $"the report's {key} count must equal the direct SQL count");
        }
    }

    private static void AssertRun(JsonElement component, SeededRun run, string decision, string[] reasons)
    {
        var state = component.GetProperty("run");
        state.GetProperty("state").GetString().ShouldBe("counted");
        state.GetProperty("run_id").GetString().ShouldBe(run.RunId.ToString("D"));
        state.GetProperty("evidence_revision").GetInt32().ShouldBe(run.Revision);
        state.GetProperty("decision").GetString().ShouldBe(decision);
        AssertReasonTexts(state.GetProperty("reasons"), reasons);
    }

    private static void AssertNone(JsonElement component, string[] reasons)
    {
        var state = component.GetProperty("run");
        state.GetProperty("state").GetString().ShouldBe("none");
        state.GetProperty("note").GetString().ShouldNotBeNullOrWhiteSpace();
        AssertReasonTexts(state.GetProperty("reasons"), reasons);
        component.GetProperty("total_cases").GetInt32().ShouldBe(0);
        Counts(component).Values.ShouldAllBe(count => count == 0);
        component.GetProperty("groups").GetArrayLength().ShouldBe(0);
    }

    private static void AssertReasonTexts(JsonElement reasons, string[] expected)
    {
        var texts = reasons.EnumerateArray().Select(item => item.GetString()!).ToList();
        texts.Count.ShouldBe(expected.Length);
        for (var index = 0; index < expected.Length; index++)
        {
            texts[index].ShouldContain($"({expected[index]})");
        }
    }

    private static JsonElement GroupOf(List<JsonElement> groups, Guid requirementId) =>
        groups.Single(group => group.GetProperty("requirement").ValueKind == JsonValueKind.Object
            && group.GetProperty("requirement").GetProperty("id").GetString() == requirementId.ToString("D"));

    private static void AssertRequirementGroup(
        JsonElement group,
        Guid requirementId,
        string title,
        string caseName,
        string outcome)
    {
        group.TryGetProperty("label", out _).ShouldBeFalse();
        var requirement = group.GetProperty("requirement");
        requirement.GetProperty("id").GetString().ShouldBe(requirementId.ToString("D"));
        requirement.GetProperty("title").GetString().ShouldBe(title);
        requirement.GetProperty("version_no").GetInt32().ShouldBe(1);
        group.GetProperty("count").GetInt32().ShouldBe(1);
        var testCase = group.GetProperty("cases").EnumerateArray().Single();
        testCase.GetProperty("name").GetString().ShouldBe(caseName);
        testCase.GetProperty("outcome").GetString().ShouldBe(outcome);
        testCase.GetProperty("outcome_label").GetString().ShouldBe("Passed");
    }

    private static List<JsonElement> Cases(JsonElement group) =>
        [.. group.GetProperty("cases").EnumerateArray()];

    private static string Normalized(JsonElement data, SeededRun run)
    {
        var text = data.GetRawText().Replace(run.RunId.ToString("D"), "<run>", StringComparison.Ordinal);
        for (var index = 1; index <= run.Cases; index++)
        {
            text = text.Replace(run.CaseId(index).ToString("D"), $"<case-{index}>", StringComparison.Ordinal);
        }

        return text;
    }
}
