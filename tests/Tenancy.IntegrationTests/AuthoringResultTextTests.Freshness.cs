using System.Net;
using System.Text.Json;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>Charging, caching, newer-evidence, language choice and size caps of a result text.</summary>
public sealed partial class AuthoringResultTextTests
{
    [Theory]
    [InlineData("release_summary")]
    [InlineData("failure_triage")]
    public async Task Charge_AnswerWithTwoViolationsRefusedTwiceIsRefunded_AcceptedConsumesOnce(string action)
    {
        await using var world = await SeedResultWorldAsync();
        var good = GoodAnswer(action);
        world.Spy.Content = good;
        await GenerateAsync(world, action);
        const string BadSummary = """{"statements":[{"text":"7777 failed tests.","citations":[64]}]}""";
        const string BadTriage =
            """{"statements":[{"text":"7777 failed tests.","citations":[64],"hypothesis":"environment","next_check":"Open log line 8888."}]}""";
        var content = action == "release_summary" ? BadSummary : BadTriage;
        var provider = new AuthoringSpyProvider(
            (_, _) => new HealingLlmResult(HealingLlmStatuses.Ok, content, 12, 0.01m));
        await using var seam = await AuthoringSeamWorld.StartAsync(Fixture, provider);
        var call = world.Calls.ShouldHaveSingleItem() with
        {
            ProjectId = seam.Project,
            Model = "healing-test-model",
            CallId = null,
        };
        call.Accepts!(content).ShouldBeFalse();
        call.Accepts!(good).ShouldBeTrue();

        var refused = await seam.InvokeAsync(call);

        refused.Status.ShouldBe(HealingLlmStatuses.SchemaViolation);
        refused.Content.ShouldBeNull();
        provider.Calls.ShouldBe(2);
        var refusedEntries = await seam.ReadCreditEntriesAsync();
        refusedEntries.ShouldNotContain(entry => entry.Kind == "consume");
        refusedEntries.Count(entry => entry.Kind == "refund").ShouldBe(1);
        (await seam.ReservedMicroAsync()).ShouldBe(0);

        content = good;
        var accepted = await seam.InvokeAsync(call);

        accepted.Status.ShouldBe(HealingLlmStatuses.Ok);
        accepted.Content.ShouldBe(good);
        provider.Calls.ShouldBe(3);
        var entries = await seam.ReadCreditEntriesAsync();
        entries.Count(entry => entry.Kind == "consume").ShouldBe(1);
        entries.Single(entry => entry.Kind == "consume").CallId.ShouldBe(accepted.CallId);
        entries.Count(entry => entry.Kind == "reserve").ShouldBe(2);
        entries.Count(entry => entry.Kind == "refund").ShouldBe(1);
        (await seam.ReservedMicroAsync()).ShouldBe(0);
        (await seam.FindCallAsync(accepted.CallId!.Value)).ShouldNotBeNull().Status.ShouldBe(HealingLlmStatuses.Ok);
    }

    [Fact]
    public async Task Cache_IsPerLanguageAndPerEvidenceRevision()
    {
        await using var world = await SeedResultWorldAsync();

        var en = await CreateAndRunAsync(world, SummaryBody(world.Release, "en"));
        (await GetAsync(world, en)).Body.GetProperty("cache_hit").GetBoolean().ShouldBeFalse();
        var vi = await CreateAndRunAsync(world, SummaryBody(world.Release, "vi"));
        (await GetAsync(world, vi)).Body.GetProperty("cache_hit").GetBoolean().ShouldBeFalse();
        world.Spy.InvokeCalls.ShouldBe(2);
        var enAgain = await CreateAndRunAsync(world, SummaryBody(world.Release, "en"));
        var hit = (await GetAsync(world, enAgain)).Body;
        hit.GetProperty("cache_hit").GetBoolean().ShouldBeTrue();
        hit.GetProperty("cost_micro").GetInt64().ShouldBe(0);
        world.Spy.InvokeCalls.ShouldBe(2);
        world.Calls.Select(call => call.Inputs.Single(input => input.SourceId == "output_language").Text)
            .ShouldBe(["en", "vi"]);

        world.Spy.Content = TriageAnswer;
        var rev2 = await CreateAndRunAsync(world, TriageBody(world.Web.RunId));
        var rev2Detail = (await GetAsync(world, rev2)).Body;
        rev2Detail.GetProperty("cache_hit").GetBoolean().ShouldBeFalse();
        rev2Detail.GetProperty("result_text").GetProperty("facts")[0].GetProperty("evidence_revision")
            .GetInt32().ShouldBe(2);
        world.Spy.InvokeCalls.ShouldBe(3);

        await ReleaseReportSeed.AddRevisionAsync(world.Run, world.Web.RunId);
        var rev3 = await CreateAndRunAsync(world, TriageBody(world.Web.RunId));
        var rev3Detail = (await GetAsync(world, rev3)).Body;
        rev3Detail.GetProperty("cache_hit").GetBoolean().ShouldBeFalse();
        rev3Detail.GetProperty("result_text").GetProperty("facts")[0].GetProperty("evidence_revision")
            .GetInt32().ShouldBe(3);
        var rev3Again = await CreateAndRunAsync(world, TriageBody(world.Web.RunId));
        var rev3Hit = (await GetAsync(world, rev3Again)).Body;
        rev3Hit.GetProperty("cache_hit").GetBoolean().ShouldBeTrue();
        rev3Hit.GetProperty("cost_micro").GetInt64().ShouldBe(0);
        world.Spy.InvokeCalls.ShouldBe(4);
        (await TextCountAsync(world)).ShouldBe(6);
    }

    [Fact]
    public async Task Get_NewerEvidenceFlag_OnlyForTheRunsTheTextRead()
    {
        await using var world = await SeedResultWorldAsync();
        var summary = await GenerateAsync(world, "release_summary");
        (await FlagAsync(world, summary)).ShouldBeFalse();

        // A run the stored decision never judged, and a run of another project, do not make the text stale.
        var unjudged = await ReleaseReportSeed.SeedRunAsync(
            world.Run, ReportTenant.Of(world.Run), "unjudged", 1, ["failed"]);
        (await FlagAsync(world, summary)).ShouldBeFalse();
        await ReleaseReportSeed.AddRevisionAsync(world.Run, unjudged.RunId);
        var sibling = await ReleaseReportSeed.SeedRunAsync(
            world.Run, ReportTenant.SiblingOf(world.Run), "sibling", 1, ["failed"]);
        await ReleaseReportSeed.AddRevisionAsync(world.Run, sibling.RunId);
        (await FlagAsync(world, summary)).ShouldBeFalse();

        world.Spy.Content = TriageAnswer;
        var triage = await GenerateAsync(world, "failure_triage"); // reads the web run at revision 2
        (await FlagAsync(world, triage)).ShouldBeFalse();

        // A new revision of the other judged run flags the summary, not the triage of the web run.
        await ReleaseReportSeed.AddRevisionAsync(world.Run, world.Api.RunId);
        (await FlagAsync(world, summary)).ShouldBeTrue();
        (await FlagAsync(world, triage)).ShouldBeFalse();

        // A new revision of the triaged run flags both; the stored text stays as it was.
        var before = (await GetAsync(world, triage)).Body.GetProperty("result_text").GetProperty("statements")
            .GetRawText();
        await ReleaseReportSeed.AddRevisionAsync(world.Run, world.Web.RunId);
        (await FlagAsync(world, summary)).ShouldBeTrue();
        (await FlagAsync(world, triage)).ShouldBeTrue();
        (await GetAsync(world, triage)).Body.GetProperty("result_text").GetProperty("statements").GetRawText()
            .ShouldBe(before);
    }

    [Fact]
    public async Task Start_LocaleChoice_FollowsRequestThenProfileThenSettings()
    {
        await using var world = await SeedResultWorldAsync();
        const string SummaryEn = "01928f00-0213-7000-8000-000000000001";
        const string SummaryVi = "01928f00-0213-7000-8000-000000000002";
        const string TriageEn = "01928f00-0213-7000-8000-000000000003";
        const string TriageVi = "01928f00-0213-7000-8000-000000000004";

        var a = await CreateAndRunAsync(world, SummaryBody(world.Release)); // settings order: vi first
        var b = await CreateAndRunAsync(world, WithProfile(SummaryBody(world.Release), SummaryVi));
        var c = await CreateAndRunAsync(world, WithProfile(SummaryBody(world.Release), SummaryEn));
        var d = await CreateAndRunAsync(world, WithProfile(SummaryBody(world.Release, "vi"), SummaryEn));

        world.Spy.Content = TriageAnswer;
        var e = await CreateAndRunAsync(world, WithProfile(TriageBody(world.Web.RunId), TriageVi));
        var f = await CreateAndRunAsync(world, WithProfile(TriageBody(world.Web.RunId), TriageEn));

        foreach (var id in new[] { a, b, c, d, e, f })
        {
            (await GetAsync(world, id)).Text("state").ShouldBe("succeeded");
        }

        world.Calls.Select(call => call.Inputs.Single(input => input.SourceId == "output_language").Text)
            .ShouldBe(["vi", "vi", "en", "vi", "vi", "en"]);
        world.Spy.InvokeCalls.ShouldBe(6);
    }

    [Fact]
    public async Task FailureTriage_TwentyFailedCasesCap_KeepsExecutionOrderAndTotals()
    {
        await using var world = await SeedResultWorldAsync();
        world.Spy.Content = TriageAnswer;
        var tenant = ReportTenant.Of(world.Run);
        var many = await ReleaseReportSeed.SeedRunAsync(world.Run, tenant, "many", 21, [.. Enumerable.Repeat("failed", 21)]);
        var exact = await ReleaseReportSeed.SeedRunAsync(world.Run, tenant, "exact", 20, [.. Enumerable.Repeat("failed", 20)]);
        var expected = JsonSerializer.Deserialize<string[]>(await world.Run.ScalarAsync<string>($$"""
            select coalesce(jsonb_agg(name order by execution_key), '[]'::jsonb)::text
              from (select tc.name, p.execution_key
                      from public.planned_execution p
                      join public.test_revision tr on tr.org_id = p.org_id and tr.id = p.case_revision_id
                      join public.test_case tc on tc.org_id = tr.org_id and tc.id = tr.case_id
                     where p.org_id = '{{world.Run.Org:D}}' and p.run_id = '{{many.RunId:D}}'
                     order by p.execution_key
                     limit 20) listed
            """))!;
        expected.Length.ShouldBe(20);

        var cappedId = await CreateAndRunAsync(world, TriageBody(many.RunId));
        var cappedDetail = (await GetAsync(world, cappedId)).Body;
        cappedDetail.GetProperty("state").GetString().ShouldBe("succeeded", cappedDetail.GetRawText());
        var capped = cappedDetail.GetProperty("result_text").GetProperty("facts").EnumerateArray().ToList();
        capped[0].GetProperty("failed_total").GetInt32().ShouldBe(21);
        capped[0].GetProperty("failed_listed").GetInt32().ShouldBe(20);
        capped[0].GetProperty("tests").GetProperty("failed").GetInt32().ShouldBe(21);
        var cappedCases = capped.Where(fact => fact.GetProperty("type").GetString() == "failed_case").ToList();
        cappedCases.Count.ShouldBe(20);
        cappedCases.Select(fact => fact.GetProperty("title").GetString()).ShouldBe(expected);
        cappedCases.All(fact => fact.GetProperty("attempts").GetInt32() == 1).ShouldBeTrue();
        await AssertStoredFactsMatchTheSchemaAsync(world, cappedId);

        var exactId = await CreateAndRunAsync(world, TriageBody(exact.RunId));
        var exactDetail = (await GetAsync(world, exactId)).Body;
        exactDetail.GetProperty("state").GetString().ShouldBe("succeeded", exactDetail.GetRawText());
        var exactFacts = exactDetail.GetProperty("result_text").GetProperty("facts").EnumerateArray().ToList();
        exactFacts[0].GetProperty("failed_total").GetInt32().ShouldBe(20);
        exactFacts[0].GetProperty("failed_listed").GetInt32().ShouldBe(20);
        exactFacts.Count(fact => fact.GetProperty("type").GetString() == "failed_case").ShouldBe(20);
        await AssertStoredFactsMatchTheSchemaAsync(world, exactId);
    }

    [Fact]
    public async Task FailureTriage_LongTitleAndErrorText_AreCutAtTheirCaps_AfterRedaction()
    {
        await using var world = await SeedResultWorldAsync();
        world.Spy.Content = TriageAnswer;
        var secret = string.Concat("hunter2", "hunter2");
        var longTitle = new string('t', 250);
        await SetTitleAsync(world, world.Web, FailedCase, longTitle);
        // A secret assignment is masked to its separator, so the text after it is what meets the cap.
        await ResultRunSeed.ErrorAsync(
            world.Run,
            world.Web,
            TimedOutCase,
            new string('ữ', 980) + $" password={secret};" + new string('ữ', 100));
        await ReleaseReportSeed.AddRevisionAsync(world.Run, world.Web.RunId);

        var id = await GenerateAsync(world, "failure_triage");

        var detail = (await GetAsync(world, id)).Body;
        detail.GetProperty("state").GetString().ShouldBe("succeeded", detail.GetRawText());
        var cases = detail.GetProperty("result_text").GetProperty("facts").EnumerateArray()
            .Where(fact => fact.GetProperty("type").GetString() == "failed_case").ToList();
        cases.Single(fact => fact.GetProperty("status").GetString() == "failed").GetProperty("title").GetString()
            .ShouldBe(new string('t', 200));
        var errorText = cases.Single(fact => fact.GetProperty("status").GetString() == "timed_out")
            .GetProperty("error_text").GetString()!;
        errorText.Length.ShouldBe(1000);
        errorText.ShouldNotContain("hunter2");
        world.Sent.ShouldNotContain("hunter2");
        detail.GetRawText().ShouldNotContain("hunter2");
        await AssertStoredFactsMatchTheSchemaAsync(world, id);
    }

    [Fact]
    public async Task ReleaseSummary_InconclusiveAndIncomplete_ShowsStoredDecisionAndMissingEvidence()
    {
        await using var world = await SeedResultWorldAsync();
        var tenant = ReportTenant.Of(world.Run);
        var release = await ReleaseReportSeed.SeedReleaseAsync(world.Run, tenant, "v-inconclusive", ["api", "web", "worker"]);
        var run = await ReleaseReportSeed.SeedRunAsync(world.Run, tenant, "inc", 2, ["passed", "passed"]);
        var policy = await ReleaseReportSeed.SeedPolicyAsync(world.Run, world.Run.Project);
        await ReleaseReportSeed.SeedDecisionAsync(
            world.Run,
            release,
            policy,
            "INCONCLUSIVE",
            ["component_inconclusive", "component_run_unbound"],
            [
                StoredComponent.Judged("api", run, "INCONCLUSIVE", "component_inconclusive"),
                StoredComponent.Missing("web"),
                StoredComponent.Missing("worker"),
            ],
            DateTimeOffset.UtcNow);

        var id = await CreateAndRunAsync(world, SummaryBody(release));

        var detail = (await GetAsync(world, id)).Body;
        detail.GetProperty("state").GetString().ShouldBe("succeeded", detail.GetRawText());
        var result = detail.GetProperty("result_text");
        result.GetProperty("decision").GetString().ShouldBe("INCONCLUSIVE");
        result.GetProperty("completeness").GetString().ShouldBe("incomplete");
        var missing = result.GetProperty("missing_evidence").EnumerateArray().ToList();
        missing.Select(row => row.GetProperty("component").GetString()).ShouldBe(["web", "worker"]);
        foreach (var row in missing)
        {
            row.GetProperty("codes").EnumerateArray().Select(code => code.GetString()).ShouldBe(["component_missing"]);
        }

        Components(result).ShouldBe(["web", "worker", "api"]);
        AssertCounts(result.GetProperty("tests"), passed: 2, failed: 0, timedOut: 0, flaky: 0);
        await AssertStoredFactsMatchTheSchemaAsync(world, id);
    }

    [Fact]
    public void CacheKey_ExistingKindParts_KeepThePinnedDigest()
    {
        var org = Guid.Parse("01928f00-0000-7000-8000-000000000001");
        var project = Guid.Parse("01928f00-0000-7000-8000-000000000002");
        var parts = new GenerationCacheKeyParts(
            "sha256:" + new string('1', 64),
            "sha256:" + new string('2', 64),
            "sha256:" + new string('3', 64),
            "sha256:" + new string('4', 64),
            "checklist",
            "checklist",
            "1",
            "1",
            "small-model",
            "1");

        GenerationCacheKey.Compute(org, project, parts)
            .ShouldBe("sha256:3d8502796840bd51e37a136f4cd924b7613f112cd4a30331c462123fd9f528aa");
        GenerationCacheKey.Compute(org, project, parts with { Action = "release_summary", OutputKind = "release_summary" })
            .ShouldNotBe("sha256:3d8502796840bd51e37a136f4cd924b7613f112cd4a30331c462123fd9f528aa");
    }

    private static async Task<Guid> CreateAndRunAsync(ResultWorld world, Dictionary<string, object?> body)
    {
        var created = await PostAsync(world, body);
        created.Status.ShouldBe(HttpStatusCode.Accepted, created.Body.GetRawText());
        var id = created.Id("generation_id");
        await RunJobAsync(world, id);
        return id;
    }

    private static Dictionary<string, object?> WithProfile(Dictionary<string, object?> body, string profile)
    {
        body["role_profile_ref"] = new { profile_id = profile, version_no = 1, source = "seed" };
        return body;
    }

    private static async Task<bool> FlagAsync(ResultWorld world, Guid generation) =>
        (await GetAsync(world, generation)).Body.GetProperty("result_text").GetProperty("newer_evidence").GetBoolean();
}
