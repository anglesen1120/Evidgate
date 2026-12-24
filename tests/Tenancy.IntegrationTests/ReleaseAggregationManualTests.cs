// Manual evidence in the release decision against a real PostgreSQL: the mode dispatch, the manual row and its
// inputs hash, the activation sweep and the parallel aggregation dedupe.
#pragma warning disable CA1861
using System.Net;
using Evidgate.Modules.Policy.Application.Releases;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed partial class ReleaseAggregationManualTests : IClassFixture<TenancyHostPool>
{
    private const string EmptyJson = "{}";
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ReleaseAggregationManualTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task AutomatedPolicy_HashUnchanged()
    {
        await using var world = await StartAsync();
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "auto-hash", "active", ("web", 'a'));
        var policy = await InsertPolicyAsync(world, "{}", active: true, fill: 'a');
        var run = await ReleaseIntegrationTests.RunWithAsync(world, ReleaseIntegrationTests.Components(("web", 'a')));
        (await ReleaseIntegrationTests.BindAsync(world, release, run)).Status.ShouldBe(HttpStatusCode.Created);
        await InsertEvaluationAsync(world, run, policy, "PASS");

        await AggregateAsync(world, release);

        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("PASS");
        (await ManualInputsAsync(world, release)).ShouldBeNull();
        (await ScalarAsync<string?>(world, release, "manual_inputs_hash")).ShouldBeNull();
        (await ScalarAsync<string>(world, release, "inputs_hash")).ShouldStartWith("sha256:");
    }

    [Fact]
    public async Task RequiredCaseAbsentFromEveryRun_Inconclusive()
    {
        await using var world = await StartAsync();
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "selector-missing", "active", ("web", 'a'));
        var requirement = await SeedRequirementAsync(world);
        var caseA = await SeedCaseAsync(world, "SEL-001");
        var caseB = await SeedCaseAsync(world, "SEL-002");
        await LinkCaseAsync(world, requirement, caseA.CaseId);
        await LinkCaseAsync(world, requirement, caseB.CaseId);
        var body = $$$"""{"release_evidence":"manual","manual_required":{"requirement_ids":["{{{requirement}}}"]}}""";
        await InsertPolicyAsync(world, body, active: true, fill: 'd');
        await SeedRevisionAsync(world, release, ComponentHash(world, ("web", 'a')), [caseA], "passed", "2026-12-24T10:00:00Z");

        await AggregateAsync(world, release);

        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("INCONCLUSIVE");
        var reasons = await ReasonsAsync(world, release);
        reasons.ShouldContain("manual_case_not_executed");
        var inputs = await ManualInputsAsync(world, release);
        inputs!.ShouldContain(caseB.CaseId.ToString("D"));
    }

    [Fact]
    public async Task ManualOnly_AllPassed_Passes()
    {
        await using var world = await StartAsync();
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "manual-pass", "active", ("web", 'a'));
        var requirement = await SeedRequirementAsync(world);
        var caseA = await SeedCaseAsync(world, "PAS-001");
        await LinkCaseAsync(world, requirement, caseA.CaseId);
        var body = $$$"""{"release_evidence":"manual","manual_required":{"requirement_ids":["{{{requirement}}}"]}}""";
        await InsertPolicyAsync(world, body, active: true, fill: 'e');
        await SeedRevisionAsync(world, release, ComponentHash(world, ("web", 'a')), [caseA], "passed", "2026-12-24T10:00:00Z");

        await AggregateAsync(world, release);

        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("PASS");
        (await ScalarAsync<string>(world, release, "completeness")).ShouldBe("complete");
        (await ReasonsAsync(world, release)).ShouldBeEmpty();
        (await ManualInputsAsync(world, release))!.ShouldContain(caseA.CaseId.ToString("D"));
        (await ScalarAsync<string>(world, release, "manual_inputs_hash")).ShouldStartWith("sha256:");
    }

    [Fact]
    public async Task NewClose_NewRow_OldRowUnchanged()
    {
        await using var world = await StartAsync();
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "manual-history", "active", ("web", 'a'));
        var requirement = await SeedRequirementAsync(world);
        var caseA = await SeedCaseAsync(world, "HIS-001");
        await LinkCaseAsync(world, requirement, caseA.CaseId);
        var body = $$$"""{"release_evidence":"manual","manual_required":{"requirement_ids":["{{{requirement}}}"]}}""";
        await InsertPolicyAsync(world, body, active: true, fill: 'f');
        await SeedRevisionAsync(world, release, ComponentHash(world, ("web", 'a')), [caseA], "failed", "2026-12-24T10:00:00Z");
        await AggregateAsync(world, release);
        var before = await DecisionFirstRowAsync(world, release);
        await SeedRevisionAsync(world, release, ComponentHash(world, ("web", 'a')), [caseA], "passed", "2026-12-24T10:05:00Z");

        await AggregateAsync(world, release);

        (await DecisionCountAsync(world, release)).ShouldBe(2);
        (await DecisionRowsAsync(world, release)).ShouldContain(before);
        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("PASS");
    }

    [Fact]
    public async Task StricterPolicy_ReaggregatesExistingPass_WithoutClose()
    {
        await using var world = await StartAsync();
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "stricter", "active", ("web", 'a'));
        var requirement = await SeedRequirementAsync(world);
        var caseA = await SeedCaseAsync(world, "STR-001");
        var caseB = await SeedCaseAsync(world, "STR-002");
        await LinkCaseAsync(world, requirement, caseA.CaseId);
        await LinkCaseAsync(world, requirement, caseB.CaseId);
        // Without a selector only the cases the runs covered are required, so the uncovered one is not seen.
        var loose = await InsertPolicyAsync(world, """{"release_evidence":"manual"}""", active: false, fill: '1');
        await ActivatePolicyAsync(world, loose);
        await SeedRevisionAsync(world, release, ComponentHash(world, ("web", 'a')), [caseA], "passed", "2026-12-24T10:00:00Z");
        await AggregateAsync(world, release);
        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("PASS");
        var first = await DecisionFirstRowAsync(world, release);

        var strict = $$$"""{"release_evidence":"manual","manual_required":{"requirement_ids":["{{{requirement}}}"]}}""";
        var strictPolicy = await InsertPolicyAsync(world, strict, active: false, fill: '2');
        await ActivatePolicyAsync(world, strictPolicy);
        await DeliverOutboxAsync(world, ReleaseAggregateContract.ManualSweepTaskType);
        await RunQueuedAsync(world, ReleaseAggregateContract.ActivatedTaskType);

        (await DecisionCountAsync(world, release)).ShouldBe(2);
        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("INCONCLUSIVE");
        (await ScalarAsync<Guid>(world, release, "policy_revision_id")).ShouldBe(strictPolicy);
        (await ManualInputsAsync(world, release))!.ShouldContain(caseB.CaseId.ToString("D"));
        (await DecisionRowsAsync(world, release)).ShouldContain(first);
    }

    [Fact]
    public async Task InputsReturningToAnEarlierState_ServeThatStateAgain()
    {
        await using var world = await StartAsync();
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "returning", "active", ("web", 'a'));
        var requirement = await SeedRequirementAsync(world);
        var covered = await SeedCaseAsync(world, "RET-001");
        var uncovered = await SeedCaseAsync(world, "RET-002");
        await LinkCaseAsync(world, requirement, covered.CaseId);
        await LinkCaseAsync(world, requirement, uncovered.CaseId);
        var body = $$$"""{"release_evidence":"manual","manual_required":{"requirement_ids":["{{{requirement}}}"]}}""";
        await InsertPolicyAsync(world, body, active: true, fill: '5');
        await SeedRevisionAsync(world, release, ComponentHash(world, ("web", 'a')), [covered], "passed", "2026-12-24T10:00:00Z");
        await AggregateAsync(world, release);
        var first = await DecisionFirstRowAsync(world, release);
        await _fixture.ExecuteAsync(
            world.Database,
            $"delete from public.requirement_link where org_id = '{world.Org:D}' and manual_test_case_id = '{uncovered.CaseId:D}'");
        await AggregateAsync(world, release);
        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("PASS");
        await LinkCaseAsync(world, requirement, uncovered.CaseId);

        var back = await AggregateAsync(world, release);
        var redelivered = await AggregateAsync(world, release);

        redelivered.ShouldBe(back);
        (await DecisionCountAsync(world, release)).ShouldBe(3);
        (await DecisionRowsAsync(world, release)).ShouldContain(first);
        var answer = await GetDecisionAsync(world, release);
        answer.GetProperty("decision").GetString().ShouldBe("INCONCLUSIVE");
        answer.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).ShouldContain("manual_case_not_executed");
    }

    [Fact]
    public async Task Both_NeedsTheAutomatedAndTheManualSide()
    {
        await using var world = await StartAsync();
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "both", "active", ("web", 'a'));
        var policy = await InsertPolicyAsync(world, """{"release_evidence":"both"}""", active: true, fill: '6');
        var run = await ReleaseIntegrationTests.RunWithAsync(world, ReleaseIntegrationTests.Components(("web", 'a')));
        (await ReleaseIntegrationTests.BindAsync(world, release, run)).Status.ShouldBe(HttpStatusCode.Created);
        await InsertEvaluationAsync(world, run, policy, "PASS");

        await AggregateAsync(world, release);

        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("INCONCLUSIVE");
        (await ReasonsAsync(world, release)).ShouldContain("manual_evidence_missing");
        var covered = await SeedCaseAsync(world, "BOT-001");
        await SeedRevisionAsync(world, release, ComponentHash(world, ("web", 'a')), [covered], "passed", "2026-12-24T10:00:00Z");

        await AggregateAsync(world, release);

        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("PASS");
        (await ScalarAsync<string>(world, release, "completeness")).ShouldBe("complete");
        (await ScalarAsync<string>(world, release, "component_evaluations::text")).ShouldContain(run.ToString("D"));
    }

    [Fact]
    public async Task TwoParallelAggregations_OneRow()
    {
        await using var world = await StartAsync();
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "parallel", "active", ("web", 'a'));
        await InsertPolicyAsync(world, """{"release_evidence":"manual"}""", active: true, fill: '3');

        var first = AggregateAsync(world, release);
        var second = AggregateAsync(world, release);
        var ids = await Task.WhenAll(first, second);

        ids[0].ShouldNotBeNull();
        ids[1].ShouldBe(ids[0]);
        (await DecisionCountAsync(world, release)).ShouldBe(1);
    }

    [Fact]
    public async Task StatementCount_SameForOneAndTwentyRevisions()
    {
        await using var world = await StartAsync();
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "statement-count", "active", ("web", 'a'));
        await InsertPolicyAsync(world, """{"release_evidence":"manual"}""", active: true, fill: '4');
        var caseSeed = await SeedCaseAsync(world, "CNT-001");
        var hash = ComponentHash(world, ("web", 'a'));
        await SeedRevisionAsync(world, release, hash, [caseSeed], "passed", "2026-12-24T10:00:00Z");
        var one = await CountedAggregateAsync(world, release);
        for (var minute = 1; minute <= 19; minute++)
        {
            await SeedRevisionAsync(
                world, release, hash, [caseSeed], minute % 2 == 0 ? "passed" : "failed",
                $"2026-12-24T10:{minute:00}:00Z");
        }

        var twenty = await CountedAggregateAsync(world, release);
        twenty.ShouldBe(one);
        twenty.ShouldBeLessThanOrEqualTo(12);
    }

    [Fact]
    public async Task StatementCount_SameForTenAndFiveHundredRequiredCases()
    {
        await using var world = await StartAsync();
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "statement-cases", "active", ("web", 'a'));
        await InsertPolicyAsync(
            world, """{"release_evidence":"manual","manual_required":{"min_priority":"high"}}""", active: true, fill: '5');
        var hash = ComponentHash(world, ("web", 'a'));
        var cases = new List<SeededCase>();
        while (cases.Count < 10)
        {
            cases.Add(await SeedCaseAsync(world, $"REQ-{cases.Count + 1:000}"));
        }

        await SeedRevisionAsync(world, release, hash, [.. cases], "passed", "2026-12-24T10:00:00Z");
        var ten = await CountedAggregateAsync(world, release);
        while (cases.Count < 500)
        {
            cases.Add(await SeedCaseAsync(world, $"REQ-{cases.Count + 1:000}"));
        }

        await SeedRevisionAsync(world, release, hash, [.. cases], "passed", "2026-12-24T11:00:00Z");
        var fiveHundred = await CountedAggregateAsync(world, release);

        fiveHundred.ShouldBe(ten);
        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("PASS");
        (await ManualInputsAsync(world, release))!.ShouldContain(cases[^1].CaseId.ToString("D"));
    }
}
