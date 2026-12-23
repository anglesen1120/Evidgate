namespace Evaluation.UnitTests;

using Evidgate.Evaluation;
using Shouldly;
using Xunit;

/// <summary>
/// A failed_subset rerun judges only part of its parent's plan: a confirmed failure still fails it, every other
/// outcome, clean or not, stays inconclusive and says why.
/// </summary>
public sealed class SubsetRerunTests
{
    private static EvaluationResult Evaluate(EvidenceRevisionInput evidence, bool emptySuiteAllowed = false) =>
        new PolicyEvaluator().Evaluate(
            evidence,
            emptySuiteAllowed
                ? Scenarios.Policy(requiredCaseKeys: [], emptySuiteAllowed: true)
                : Scenarios.Policy(),
            Scenarios.NoExceptions);

    [Fact]
    public void Evaluate_CleanSubset_IsInconclusiveWithTheSubsetReason()
    {
        var result = Evaluate(Scenarios.Evidence(subsetRerun: true));

        result.Completeness.ShouldBe(EvaluationCompleteness.Complete);
        result.Outcome.ShouldBe(EvaluationOutcome.AllPassed);
        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        result.Reasons.Select(EvaluationCodes.Code).ShouldBe(["subset_rerun"]);
    }

    [Fact]
    public void Evaluate_SubsetWithAConfirmedFailure_StaysFailed()
    {
        var result = Evaluate(
            Scenarios.Evidence(results: [Scenarios.Result(CaseStatus.Failed)], subsetRerun: true));

        result.Decision.ShouldBe(EvaluationDecision.Fail);
        result.Reasons.Select(EvaluationCodes.Code).ShouldBe(["required_assertion_failed"]);
    }

    [Fact]
    public void Evaluate_IncompleteSubset_CarriesTheSubsetReasonWithItsMissingReasons()
    {
        var result = Evaluate(Scenarios.Evidence(missing: [MissingReasonCode.MissingShard], subsetRerun: true));

        result.Completeness.ShouldBe(EvaluationCompleteness.Incomplete);
        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        result.Reasons.Select(EvaluationCodes.Code).ShouldBe(["missing_shard", "subset_rerun"]);
    }

    [Fact]
    public void Evaluate_SubsetWithASkippedRequiredCase_CarriesTheSubsetReasonToo()
    {
        var result = Evaluate(
            Scenarios.Evidence(results: [Scenarios.Result(CaseStatus.Skipped)], subsetRerun: true));

        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        result.Reasons.Select(EvaluationCodes.Code).ShouldBe(["critical_not_executed", "subset_rerun"]);
    }

    [Fact]
    public void Evaluate_SubsetWithAnAllowedEmptySuite_DoesNotPass()
    {
        var result = Evaluate(
            Scenarios.Evidence(results: [], expectedExecutionCount: 0, suiteDeclaredEmpty: true, subsetRerun: true),
            emptySuiteAllowed: true);

        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        result.Reasons.Select(EvaluationCodes.Code).ShouldBe(["subset_rerun"]);
    }

    [Fact]
    public void Evaluate_SameEvidenceOfANonSubsetRun_StillPasses()
    {
        var result = Evaluate(Scenarios.Evidence());

        result.Decision.ShouldBe(EvaluationDecision.Pass);
        result.Reasons.Select(EvaluationCodes.Code).ShouldBe(["scope_build_policy_pinned"]);
    }

    [Fact]
    public void Evaluate_SubsetWithALayerProposingPass_StaysInconclusive()
    {
        var evaluator = new PolicyEvaluator([new PromotingLayer()]);

        var result = evaluator.Evaluate(
            Scenarios.Evidence(subsetRerun: true),
            Scenarios.Policy(),
            Scenarios.NoExceptions);

        result.CoreDecision.ShouldBe(EvaluationDecision.Inconclusive);
        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        result.Reasons.Select(EvaluationCodes.Code).ShouldBe(["subset_rerun"]);
    }

    [Fact]
    public void Evaluate_SubsetWithAQuarantinedNonCriticalFailure_StaysInconclusiveAndNamesBoth()
    {
        var exceptions = Scenarios.NoExceptions with { QuarantinedCaseIds = [Scenarios.CheckoutCaseId] };
        var result = new PolicyEvaluator().Evaluate(
            Scenarios.Evidence(results: [Scenarios.Result(CaseStatus.Failed)], subsetRerun: true),
            Scenarios.Policy(),
            exceptions);

        result.Completeness.ShouldBe(EvaluationCompleteness.Complete);
        result.Outcome.ShouldBe(EvaluationOutcome.HasFailures);
        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        result.QuarantinedCases.ShouldBe([Scenarios.CheckoutCaseId]);
        result.Reasons.Select(EvaluationCodes.Code).ShouldBe(["quarantined_case_failed", "subset_rerun"]);
    }

    [Fact]
    public void Evaluate_SubsetWithAWaivedGatingFailure_StaysFailedAndIsAnnotated()
    {
        var exceptions = Scenarios.NoExceptions with { WaivedCaseIds = [Scenarios.CheckoutCaseId] };
        var result = new PolicyEvaluator().Evaluate(
            Scenarios.Evidence(results: [Scenarios.Result(CaseStatus.Failed)], subsetRerun: true),
            Scenarios.Policy(),
            exceptions);

        result.Completeness.ShouldBe(EvaluationCompleteness.Complete);
        result.Outcome.ShouldBe(EvaluationOutcome.HasFailures);
        result.Decision.ShouldBe(EvaluationDecision.Fail);
        result.Reasons.Select(EvaluationCodes.Code).ShouldBe(["required_assertion_failed", "waiver_approved"]);
    }

    [Fact]
    public void Evaluate_SubsetWithinTheFlakyBudget_StaysInconclusive()
    {
        var evidence = Scenarios.Evidence(subsetRerun: true) with
        {
            Attempts = Scenarios.Attempts(CaseStatus.Failed, CaseStatus.Passed),
        };

        var result = new PolicyEvaluator().Evaluate(evidence, Scenarios.Policy(flakyBudget: 1), Scenarios.NoExceptions);

        result.Decision.ShouldBe(EvaluationDecision.Inconclusive);
        result.Reasons.Select(EvaluationCodes.Code).ShouldBe(["flaky_within_budget", "subset_rerun"]);
    }

    private sealed class PromotingLayer : IDecisionLayer
    {
        public int Order => 1;

        public DecisionLayerResult Apply(DecisionLayerContext context) => new([], EvaluationDecision.Pass);
    }
}
