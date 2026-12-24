using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Evidgate.Modules.Authoring.Application.Import.Formats;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Application.Reports.Rendering;
using Evidgate.Modules.Authoring.Application.Reports.Sections;
using Shouldly;
using UglyToad.PdfPig;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The automated results section: each component's counted run, decision and counts over distinct cases, and its
/// cases grouped by the current requirements of the manual cases they link to. A missing decision or run never passes.
/// </summary>
public sealed class AutomatedResultsSectionBuilderTests
{
    private static readonly Guid RunOne = ReportSectionFixture.Id(30);
    private static readonly Guid RunTwo = ReportSectionFixture.Id(31);
    private static readonly Guid RequirementB = ReportSectionFixture.Id(32);
    private static readonly Guid DecisionId = ReportSectionFixture.Id(33);
    private static readonly Guid RequirementLink = ReportSectionFixture.Id(34);
    private static readonly Guid ManualCaseLink = ReportSectionFixture.Id(35);
    private static readonly Guid AutomatedId = ReportSectionFixture.Id(50);
    private const string HostileKey = "=SUM(1+1)\n+1";
    private const string HostileLabel = "<b>x</b><script>alert(1)</script>";
    private const string HostileCaseName = "=cmd|' /C calc'!A0 & <i>inside</i>";

    private readonly AutomatedResultsSectionBuilder _builder = new();

    [Fact]
    public void SectionId_IsTheStableIdACreateRequestNames() => _builder.SectionId.ShouldBe("automated_results");

    [Theory]
    [InlineData("en", "Automated results", "Kết quả tự động", "Not linked to a current requirement", "no run decision was used", "Passed|Failed|Timed out|Error|Blocked|Skipped|Flaky|Unknown|No result", "A component failed (component_failed)", "No counted run is bound to a component (component_run_unbound)")]
    [InlineData("vi", "Kết quả tự động", "Automated results", "Chưa liên kết với yêu cầu hiện hành nào", "không dùng quyết định của lượt chạy nào", "Đạt|Không đạt|Quá thời gian|Lỗi|Bị chặn|Bỏ qua|Chập chờn|Không rõ|Chưa có kết quả", "Thành phần không đạt (component_failed)", "Không có lượt chạy được tính nào gắn với thành phần (component_run_unbound)")]
    public void Build_ReleaseComponents_ShowsDecisionsCountsAndRequirementGroups(
        string language,
        string title,
        string otherTitle,
        string notLinked,
        string noRunNote,
        string outcomeWords,
        string failedReason,
        string unboundReason)
    {
        var data = _builder.Build(MixedSource(language)).AsObject();

        data["title"]!.GetValue<string>().ShouldBe(title);
        data["title"]!.GetValue<string>().ShouldNotBe(otherTitle);
        var components = data["components"]!.AsArray();
        components.Count.ShouldBe(3);

        var api = components[0]!;
        api["key"]!.GetValue<string>().ShouldBe("api");
        api["label"]!.GetValue<string>().ShouldBe("API service");
        api["digest"]!.GetValue<string>().ShouldBe("sha256:" + new string('a', 12));
        api["run"]!["state"]!.GetValue<string>().ShouldBe("counted");
        api["run"]!["run_id"]!.GetValue<string>().ShouldBe(RunOne.ToString("D"));
        api["run"]!["evidence_revision"]!.GetValue<int>().ShouldBe(4);
        api["run"]!["decision"]!.GetValue<string>().ShouldBe("PASS");
        api["total_cases"]!.GetValue<int>().ShouldBe(6);
        api["counts"]!.AsArray().Select(row => row!["key"]!.GetValue<string>()).ShouldBe(ReportOutcomes.Ordered);
        api["counts"]!.AsArray().Select(row => row!["label"]!.GetValue<string>()).ShouldBe(outcomeWords.Split('|'));
        api["counts"]!.AsArray().Sum(row => row!["count"]!.GetValue<int>()).ShouldBe(6);

        var groups = api["groups"]!.AsArray();
        groups.Select(group => group!["requirement"]?["ref"]?.GetValue<string>()).ShouldBe(["REQ-1", "REQ-2", null]);
        groups[0]!["requirement"]!["title"]!.GetValue<string>().ShouldBe("Authenticate");
        groups[0]!["requirement"]!["version_no"]!.GetValue<int>().ShouldBe(2);
        groups[0]!["count"]!.GetValue<int>().ShouldBe(2);
        groups[1]!["requirement"]!["id"]!.GetValue<string>().ShouldBe(RequirementB.ToString("D"));
        groups[1]!["count"]!.GetValue<int>().ShouldBe(2);
        groups[2]!["label"]!.GetValue<string>().ShouldBe(notLinked);
        groups[2]!["count"]!.GetValue<int>().ShouldBe(4);
        groups[0]!["cases"]!.AsArray().Select(testCase => testCase!["name"]!.GetValue<string>()).ShouldBe(["Alpha", "Gamma"]);
        groups[0]!["cases"]![0]!["outcome_label"]!.GetValue<string>().ShouldBe(outcomeWords.Split('|')[0]);
        groups[0]!["cases"]![1]!["outcome_label"]!.GetValue<string>().ShouldBe(outcomeWords.Split('|')[6]);
        groups[2]!["cases"]!.AsArray().Select(testCase => testCase!["outcome"]!.GetValue<string>())
            .ShouldBe([ReportOutcomes.Failed, ReportOutcomes.Skipped, ReportOutcomes.Unknown, ReportOutcomes.NoResult]);

        var web = components[1]!;
        web["key"]!.GetValue<string>().ShouldBe("web");
        web["label"].ShouldBeNull();
        web["digest"].ShouldBeNull();
        web["run"]!["decision"]!.GetValue<string>().ShouldBe("FAIL");
        web["run"]!["reasons"]![0]!.GetValue<string>().ShouldBe(failedReason);
        web["total_cases"]!.GetValue<int>().ShouldBe(1);
        web["groups"]!.AsArray().Count.ShouldBe(2);

        var worker = components[2]!;
        worker["run"]!["state"]!.GetValue<string>().ShouldBe("none");
        worker["run"]!["note"]!.GetValue<string>().ShouldBe(noRunNote);
        worker["run"]!["reasons"]![0]!.GetValue<string>().ShouldBe(unboundReason);
        worker["run"]!["decision"].ShouldBeNull();
        worker["total_cases"]!.GetValue<int>().ShouldBe(0);
        worker["counts"]!.AsArray().Sum(row => row!["count"]!.GetValue<int>()).ShouldBe(0);
        worker["groups"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public void Build_Digest_IsShortenedToTheSha256PrefixAndTwelveHexCharacters()
    {
        var component = Component("worker", null, "sha256:" + new string('b', 64), null, null, null, []);
        var digest = _builder.Build(Source("en", [component])).AsObject()["components"]![0]!["digest"]!.GetValue<string>();
        var shortDigest = "sha256:" + new string('b', 12);

        digest.ShouldBe(shortDigest);
        digest.Length.ShouldBe(19);
    }

    [Theory]
    [InlineData("PASS", "PASS")]
    [InlineData("FAIL", "FAIL")]
    [InlineData("INCONCLUSIVE", "INCONCLUSIVE")]
    [InlineData(null, null)]
    public void Build_EveryDecisionValueAndAMissingOne_IsWrittenAsRecordedAndNeverAsPassed(string? decision, string? expected)
    {
        var component = Component("api", null, null, RunOne, 1, decision, [], Case(50, "Alpha", ReportOutcomes.Failed));
        var run = _builder.Build(Source("en", [component])).AsObject()["components"]![0]!["run"]!;

        run["state"]!.GetValue<string>().ShouldBe("counted");
        run["decision"]?.GetValue<string>().ShouldBe(expected);
        (run["decision"]?.GetValue<string>() == "PASS").ShouldBe(expected == "PASS");
    }

    [Fact]
    public void Build_NoRun_ReasonsStillShowWordsWithCode()
    {
        var component = Component("worker", null, null, null, null, null, ["component_run_unbound", "some_future_code"]);
        var run = _builder.Build(Source("en", [component])).AsObject()["components"]![0]!["run"]!;

        run["reasons"]!.AsArray().Select(reason => reason!.GetValue<string>())
            .ShouldBe(["No counted run is bound to a component (component_run_unbound)", "some_future_code"]);
    }

    [Theory]
    [InlineData("manual_evidence_missing", "No manual evidence is recorded", "Chưa ghi nhận bằng chứng thủ công")]
    [InlineData("manual_case_not_passed", "A required manual case did not pass", "Ca kiểm thử thủ công bắt buộc không đạt")]
    [InlineData("manual_case_not_executed", "A required manual case was not executed", "Ca kiểm thử thủ công bắt buộc chưa được thực thi")]
    [InlineData("manual_release_mismatch", "Manual evidence was recorded for a different release component set", "Bằng chứng thủ công được ghi cho tập thành phần phát hành khác")]
    [InlineData("component_digest_mismatch", "A component run does not match the release digest", "Lượt chạy của thành phần không khớp digest của bản phát hành")]
    [InlineData("component_run_unbound", "No counted run is bound to a component", "Không có lượt chạy được tính nào gắn với thành phần")]
    [InlineData("component_not_evaluated", "A component's run was not evaluated", "Lượt chạy của thành phần chưa được đánh giá")]
    [InlineData("component_failed", "A component failed", "Thành phần không đạt")]
    [InlineData("component_inconclusive", "A component's result is inconclusive", "Kết quả của thành phần chưa kết luận")]
    [InlineData("mixed_policy_revisions", "Components were judged under different policy revisions", "Các thành phần được đánh giá theo các phiên bản chính sách khác nhau")]
    [InlineData("aggregation_bound_exceeded", "The release has more bindings than one aggregation reads", "Bản phát hành có nhiều liên kết hơn số một lần tổng hợp đọc được")]
    public void Build_EveryRecordedReasonCode_ShowsItsWordsAndCodeInBothLanguages(string code, string english, string vietnamese)
    {
        foreach (var (language, words) in new[] { ("en", english), ("vi", vietnamese) })
        {
            var component = Component("api", null, null, RunOne, 1, "FAIL", [code]);
            var reason = _builder.Build(Source(language, [component])).AsObject()["components"]![0]!["run"]!["reasons"]![0]!.GetValue<string>();
            reason.ShouldBe($"{words} ({code})");
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void Build_Release_SectionCarriesScopeNoteAndTestPlanShowsReleaseName(string language)
    {
        var source = MixedSource(language);
        var automated = _builder.Build(source).AsObject();
        var plan = new TestPlanSectionBuilder().Build(source).AsObject();
        var traceability = new TraceabilitySectionBuilder().Build(source).AsObject();
        var note = language == "en"
            ? "Only requirements that have a test case in this release are listed. Requirements without one are not listed, so this is not full requirement coverage."
            : "Chỉ liệt kê các yêu cầu có ca kiểm thử trong bản phát hành này. Yêu cầu không có ca kiểm thử không được liệt kê, nên đây không phải là độ phủ yêu cầu đầy đủ.";

        automated["scope_note"]!.GetValue<string>().ShouldBe(note);
        plan["scope_note"]!.GetValue<string>().ShouldBe(note);
        traceability["scope_note"]!.GetValue<string>().ShouldBe(note);
        plan["scope"]!["selected"]![0]!["title"]!.GetValue<string>().ShouldBe("Release 1");
    }

    [Fact]
    public void Build_NonReleaseScope_HasNoScopeNoteInAnySection()
    {
        var source = ReportSectionFixture.Source();
        _builder.Build(source).AsObject().ContainsKey("scope_note").ShouldBeFalse();
        new TestPlanSectionBuilder().Build(source).AsObject().ContainsKey("scope_note").ShouldBeFalse();
        new TraceabilitySectionBuilder().Build(source).AsObject().ContainsKey("scope_note").ShouldBeFalse();
    }

    [Fact]
    public void Map_HostileComponentKeyLabelAndCaseName_StayPlainTextInTheDocument()
    {
        var section = MapSection(HostileSource());

        section.Blocks.OfType<ReportHeading>().Select(heading => heading.Text).ShouldContain(HostileKey);
        var keyValues = section.Blocks.OfType<ReportTable>().First();
        keyValues.Rows.SelectMany(row => row).ShouldContain(HostileLabel);
        var caseTable = section.Blocks.OfType<ReportTable>().Last();
        caseTable.Rows.Single().ShouldBe(["Not linked to a current requirement", HostileCaseName, "Failed"]);
    }

    [Fact]
    public void Render_HostileComponentAndCaseNames_StayTextInXlsxDocxAndPdf()
    {
        var snapshot = ReportSnapshotBuilder.Build(HostileSource(), new ReportSectionRegistry([_builder]), CancellationToken.None);
        using var json = JsonDocument.Parse(snapshot.CanonicalPayload);
        var document = ReportDocumentMapper.Map(json.RootElement);

        using var xlsx = new MemoryStream();
        ReportXlsxRenderer.Render(document, xlsx, CancellationToken.None);
        using var sheets = new ZipArchive(xlsx, ZipArchiveMode.Read);
        var parts = sheets.Entries.Where(entry => entry.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal)).Select(LoadXml).ToList();
        parts.SelectMany(part => part.Descendants()).ShouldNotContain(node => node.Name.LocalName == "f");
        var cells = parts.SelectMany(part => part.Descendants()).Where(node => node.Name.LocalName == "t")
            .Select(node => XlsxFormat.Unescape(node.Value)).ToList();
        cells.ShouldContain("'" + HostileCaseName);
        cells.ShouldContain(HostileLabel);
        cells.ShouldNotContain(cell => cell.StartsWith('='));

        using var docx = new MemoryStream();
        ReportDocxRenderer.Render(document, docx, CancellationToken.None);
        using var package = new ZipArchive(docx, ZipArchiveMode.Read);
        var runs = LoadXml(package.GetEntry("word/document.xml").ShouldNotBeNull())
            .Descendants().Where(node => node.Name.LocalName == "t").Select(node => node.Value).ToList();
        runs.ShouldContain(HostileCaseName);
        runs.ShouldContain(HostileLabel);

        using var pdf = new MemoryStream();
        ReportPdfRenderer.Render(document, pdf, CancellationToken.None);
        using var read = PdfDocument.Open(pdf.ToArray());
        var text = string.Join('\n', read.GetPages().Select(page => page.Text));
        text.ShouldContain("<script>");
        text.ShouldContain("=cmd|");
    }

    private static ReportSource HostileSource()
    {
        var component = Component(HostileKey, HostileLabel, null, RunOne, 1, "FAIL", [], new ReportAutomatedCase(AutomatedId, HostileCaseName, ReportOutcomes.Failed));
        var source = Source("en", [component]) with
        {
            CaseLinks = [new ReportCaseLink(AutomatedId, ReportSectionFixture.StaleCase)],
        };
        return source with { Request = source.Request with { Sections = [ReportSectionIds.AutomatedResults] } };
    }

    private static XDocument LoadXml(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return XDocument.Load(stream);
    }

    [Fact]
    public void Map_DecisionValuesAndAMissingDecision_ShowTheValueVerbatimAndNeverPassed()
    {
        var decided = Component("api", null, null, RunOne, 1, "FAIL", [], Case(50, "Alpha", ReportOutcomes.Passed));
        var missing = Component("web", "Web", null, RunTwo, 2, null, [], Case(51, "Beta", ReportOutcomes.Passed));
        var section = MapSection(Source("en", [decided, missing]));

        var decisions = section.Blocks.OfType<ReportTable>()
            .SelectMany(table => table.Rows)
            .Where(row => row.Count == 2 && row[0] == "Decision")
            .Select(row => row[1])
            .ToList();
        decisions.ShouldBe(["FAIL", string.Empty]);
    }

    [Fact]
    public void Render_AutomatedResultsSection_SucceedsInEveryFormat()
    {
        var decided = Component("api", "API", "sha256:" + new string('a', 64), RunOne, 4, "INCONCLUSIVE", ["component_inconclusive"], Case(50, "Alpha", ReportOutcomes.Flaky));
        var source = Source("en", [decided]) with
        {
            CaseLinks = [new ReportCaseLink(ReportSectionFixture.Id(50), ReportSectionFixture.CurrentCase)],
        };
        var snapshot = ReportSnapshotBuilder.Build(
            source with { Request = source.Request with { Sections = [ReportSectionIds.AutomatedResults] } },
            new ReportSectionRegistry([_builder]),
            CancellationToken.None);

        foreach (var format in ReportGoldenSources.Formats)
        {
            ReportGoldenSources.Render(snapshot.CanonicalPayload, format).Length.ShouldBeGreaterThan(0);
        }
    }

    [Fact]
    public void RowCount_AtTheTraceLimitIsAllowed_OneAboveIsRefusedAsTooLarge()
    {
        AutomatedResultsSectionBuilder.RowCount(Rows(TestReportLimits.MaxTraceRows)).ShouldBe(TestReportLimits.MaxTraceRows);
        var over = Rows(TestReportLimits.MaxTraceRows + 1);
        Should.Throw<ReportBuildException>(() => AutomatedResultsSectionBuilder.RowCount(over))
            .Message.ShouldStartWith(ReportBuildException.TooLarge);

        var failure = Should.Throw<ReportBuildException>(() => _builder.Build(over));
        failure.Message.ShouldStartWith(ReportBuildException.TooLarge);
        failure.Message.ShouldContain("automated results");
    }

    [Fact]
    public void RowCount_CountsACaseUnderTwoRequirementsTwice_AndAnUnlinkedCaseOnce()
    {
        AutomatedResultsSectionBuilder.RowCount(MixedSource("en")).ShouldBe(10);
    }

    private ReportDocumentSection MapSection(ReportSource source)
    {
        var snapshot = ReportSnapshotBuilder.Build(
            source with { Request = source.Request with { Sections = [ReportSectionIds.AutomatedResults] } },
            new ReportSectionRegistry([_builder]),
            CancellationToken.None);
        using var json = JsonDocument.Parse(snapshot.CanonicalPayload);
        return ReportDocumentMapper.Map(json.RootElement).Sections.Single();
    }

    private static ReportSource MixedSource(string language)
    {
        ReportAutomatedCase[] cases =
        [
            Case(50, "Alpha", ReportOutcomes.Passed),
            Case(51, "Beta", ReportOutcomes.Failed),
            Case(52, "Gamma", ReportOutcomes.Flaky),
            Case(53, "Delta", ReportOutcomes.Skipped),
            Case(54, "Epsilon", ReportOutcomes.Unknown),
            Case(55, "Zeta", ReportOutcomes.NoResult),
        ];
        var api = Component("api", "API service", "sha256:" + new string('a', 64), RunOne, 4, "PASS", [], cases);
        var web = Component("web", null, null, RunTwo, 7, "FAIL", ["component_failed"], Case(56, "Net", ReportOutcomes.Error));
        var worker = Component("worker", "Worker", "sha256:" + new string('b', 64), null, null, null, ["component_run_unbound"]);
        ReportCaseLink[] links =
        [
            new(cases[0].CaseId, ReportSectionFixture.CurrentCase),
            new(cases[1].CaseId, ReportSectionFixture.StaleCase),
            new(cases[2].CaseId, ReportSectionFixture.CurrentCase),
            new(web.Cases[0].CaseId, ReportSectionFixture.CurrentCase),
        ];
        return Source(language, [api, web, worker], links);
    }

    private static ReportSource Source(string language, IReadOnlyList<ReportAutomatedComponent> components, IReadOnlyList<ReportCaseLink>? links = null)
    {
        var source = ReportSectionFixture.Source(language, ReportScopeKinds.Release);
        return source with
        {
            ScopeTitle = "Release 1",
            Requirements =
            [
                .. source.Requirements,
                new ReportRequirement(RequirementB, "user_story", "Bill", "REQ-2", ReportSectionFixture.Feature, null, ReportSectionFixture.CurrentVersion, 2, "Bill body", "sha256:d"),
            ],
            Links =
            [
                .. source.Links,
                new ReportLink(RequirementLink, RequirementB, ReportSectionFixture.CurrentVersion, 2, null, ReportSectionFixture.CurrentCase),
            ],
            Components = components,
            CaseLinks = links ?? [],
        };
    }

    // `count` automated cases with no requirement link: each is one row in the unlinked group.
    private static ReportSource Rows(int count)
    {
        var cases = Enumerable.Range(0, count)
            .Select(i => new ReportAutomatedCase(ReportSectionFixture.Id(100_000 + i), "Case " + i, ReportOutcomes.Passed))
            .ToList();
        var component = Component("api", null, null, RunOne, 1, "PASS", [], [.. cases]);
        var source = ReportSectionFixture.Source("en", ReportScopeKinds.Release);
        return source with { Components = [component] };
    }

    private static ReportAutomatedComponent Component(
        string key,
        string? label,
        string? digest,
        Guid? runId,
        int? revision,
        string? decision,
        IReadOnlyList<string> reasons,
        params ReportAutomatedCase[] cases) =>
        new(key, label, digest, runId, revision, decision, reasons, cases);

    private static ReportAutomatedCase Case(int id, string name, string outcome) =>
        new(ReportSectionFixture.Id(id), name, outcome);
}
