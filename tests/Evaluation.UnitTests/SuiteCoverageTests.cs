namespace Evaluation.UnitTests;

using Evidgate.Evaluation;
using Shouldly;
using Xunit;

/// <summary>
/// A run that planned fewer than the required members of its pinned suite revision never passes a policy that demands
/// the whole suite: one with no required cases, or one that names the suite.
/// </summary>
public sealed class SuiteCoverageTests
{
    private const string OtherSuite = "regression";

    public static TheoryData<string[], string[]> DemandingPolicies => new()
    {
        { [], [] },
        { [], [Scenarios.SmokeSuite] },
        { [Scenarios.CheckoutKey], [Scenarios.SmokeSuite] },
    };

    private static EvaluationResult Evaluate(
        EvidenceRevisionInput evidence,
        PolicyRevisionInput? policy = null,
        ExceptionsSnapshotInput? exceptions = null) =>
        new PolicyEvaluator().Evaluate(
            evidence,
            policy ?? Scenarios.Policy(requiredCaseKeys: [], requiredArtifactKinds: []),
            exceptions ?? Scenarios.NoExceptions);

    private static string[] Codes(EvaluationResult result) => [.. result.Reasons.Select(EvaluationCodes.Code)];

    /// <summary>The version is stored on every evaluation row and filters the existing-row read.</summary>
    [Fact]
    public void EvaluatorVersion_NamesTheCoverageRule() => IPolicyEvaluator.EvaluatorVersion.ShouldBe("1.4.0");

    [Theory]
    [MemberData(nameof(DemandingPolicies))]
    public void Evaluate_NarrowRunUnderADemandingPolicy_IsInconclusive(string[] cases, string[] suites)
    {
        var result = Evaluate(
            Scenarios.Evidence(suite: Scenarios.Narrow),
            Scenarios.Policy(requiredCaseKeys: cases, requiredSuiteKeys: suites, requiredArtifactKinds: []));

        result.Completeness.ShouldBe(EvaluationCompleteness.Complete);
        result.Outcome.ShouldBe(EvaluationOutcome.AllPassed);
        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        result.CoreDecision.ShouldBe(EvaluationDecision.Inconclusive);
        Codes(result).ShouldBe(["suite_not_covered"]);
    }

    [Theory]
    [MemberData(nameof(DemandingPolicies))]
    public void Evaluate_CoveredRunUnderADemandingPolicy_Passes(string[] cases, string[] suites)
    {
        var result = Evaluate(
            Scenarios.Evidence(),
            Scenarios.Policy(requiredCaseKeys: cases, requiredSuiteKeys: suites, requiredArtifactKinds: []));

        result.Decision.ShouldBe(EvaluationDecision.Pass);
        Codes(result).ShouldBe(["scope_build_policy_pinned"]);
    }

    [Fact]
    public void Evaluate_NarrowRunUnderAPolicyThatOnlyListsCases_Passes()
    {
        var result = Evaluate(Scenarios.Evidence(suite: Scenarios.Narrow), Scenarios.Policy(requiredArtifactKinds: []));

        result.Decision.ShouldBe(EvaluationDecision.Pass);
        Codes(result).ShouldBe(["scope_build_policy_pinned"]);
    }

    [Fact]
    public void Evaluate_ListedCasesAndAnotherRequiredSuite_DoesNotDemandThisSuite()
    {
        var result = Evaluate(
            Scenarios.Evidence(suite: Scenarios.Narrow),
            Scenarios.Policy(requiredSuiteKeys: [OtherSuite], requiredArtifactKinds: []));

        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        Codes(result).ShouldBe(["missing_result"]);
    }

    [Fact]
    public void Evaluate_NoListedCasesAndAnotherRequiredSuite_StillDemandsThisSuite()
    {
        var result = Evaluate(
            Scenarios.Evidence(suite: Scenarios.Narrow),
            Scenarios.Policy(requiredCaseKeys: [], requiredSuiteKeys: [OtherSuite], requiredArtifactKinds: []));

        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        Codes(result).ShouldBe(["missing_result", "suite_not_covered"]);
    }

    [Fact]
    public void Evaluate_NarrowRunWithAConfirmedFailure_StaysFailed()
    {
        var result = Evaluate(Scenarios.Evidence(
            results: [Scenarios.Result(CaseStatus.Failed)],
            suite: Scenarios.Narrow));

        result.Decision.ShouldBe(EvaluationDecision.Fail);
        Codes(result).ShouldBe(["required_assertion_failed"]);
    }

    [Fact]
    public void Evaluate_NarrowRunWithAMissingShard_CarriesBothReasons()
    {
        var result = Evaluate(Scenarios.Evidence(
            missing: [MissingReasonCode.MissingShard],
            suite: Scenarios.Narrow));

        result.Completeness.ShouldBe(EvaluationCompleteness.Incomplete);
        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        Codes(result).ShouldBe(["missing_shard", "suite_not_covered"]);
    }

    [Fact]
    public void Evaluate_NarrowSubsetRerun_CarriesBothReasons()
    {
        var result = Evaluate(Scenarios.Evidence(subsetRerun: true, suite: Scenarios.Narrow));

        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        Codes(result).ShouldBe(["subset_rerun", "suite_not_covered"]);
    }

    [Fact]
    public void Evaluate_NarrowRunWithASkippedCase_CarriesBothReasons()
    {
        var result = Evaluate(Scenarios.Evidence(
            results: [Scenarios.Result(CaseStatus.Skipped)],
            suite: Scenarios.Narrow));

        Codes(result).ShouldBe(["critical_not_executed", "suite_not_covered"]);
    }

    [Fact]
    public void Evaluate_NarrowForkRun_CarriesBothReasons()
    {
        var result = Evaluate(Scenarios.Evidence(advisoryOnly: true, suite: Scenarios.Narrow));

        Codes(result).ShouldBe(["advisory_only_run", "suite_not_covered"]);
    }

    [Fact]
    public void Evaluate_NarrowRunWithAQuarantinedFailure_StaysInconclusiveAndNamesBoth()
    {
        var result = Evaluate(
            Scenarios.Evidence(results: [Scenarios.Result(CaseStatus.Failed)], suite: Scenarios.Narrow),
            exceptions: Scenarios.NoExceptions with { QuarantinedCaseIds = [Scenarios.CheckoutCaseId] });

        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        Codes(result).ShouldBe(["quarantined_case_failed", "suite_not_covered"]);
    }

    [Fact]
    public void Evaluate_MoreCoveredThanRequired_IsNotTreatedAsCovered()
    {
        var result = Evaluate(Scenarios.Evidence(suite: new SuiteCoverageInput(Scenarios.SmokeSuite, 1, 2)));

        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        Codes(result).ShouldBe(["suite_not_covered"]);
    }

    [Fact]
    public void Evaluate_SuiteWithNoRequiredMember_IsCovered()
    {
        var result = Evaluate(Scenarios.Evidence(suite: new SuiteCoverageInput(Scenarios.SmokeSuite, 0, 0)));

        result.Decision.ShouldBe(EvaluationDecision.Pass);
    }
}
