using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Policy.Application.Releases;
using Evidgate.Modules.Policy.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The manual evidence rule without a database: the component-hash filter and the mismatch marking, the unreadable
/// revision, the required set (explicit and derived), the latest-closed-winner order with the revision-id tie, the
/// status map, completeness, the revision statuses, the bounds, and the <c>both</c> combination over the whole 3x3
/// matrix. The reader and storage halves are exercised by the release aggregation integration suite.
/// </summary>
public sealed class ManualEvidenceRulesTests
{
    private const string ReleaseHash = "sha256:release-components";
    private static readonly Guid CaseA = Guid.Parse("0190a000-0000-7000-8000-0000000000a1");
    private static readonly Guid CaseB = Guid.Parse("0190a000-0000-7000-8000-0000000000b2");
    private static readonly Guid VersionA = Guid.Parse("0190a000-0000-7000-8000-0000000000c3");
    private static readonly Guid VersionB = Guid.Parse("0190a000-0000-7000-8000-0000000000d4");
    private static readonly DateTimeOffset Earlier = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AutomatedInputsHash_KeepsTheValueFromBeforeManualEvidence()
    {
        var run = Guid.Parse("0190a000-0000-7000-8000-000000000003");

        var hash = AggregateReleaseDecisionCommandHandler.InputsHash(
            Guid.Parse("0190a000-0000-7000-8000-000000000001"),
            Guid.Parse("0190a000-0000-7000-8000-000000000002"),
            [
                new ComponentEvaluation("api", run, 1, "evaluated", "PASS", []),
                new ComponentEvaluation("web", null, null, "missing", null, ["component_run_unbound"]),
            ]);

        hash.ShouldBe("sha256:c1aa86c75366c7f9c2e8bbd617d7ca45d5167cd9b8ff395daa3668af310ea4b6");
    }

    // ---- decision and reason rows ------------------------------------------------

    [Fact]
    public void Failed_WinsOverMissing()
    {
        var revision = Revision(1, Results(CaseA, VersionA, "failed"));

        var aggregate = Evaluate([revision], Required(CaseA, CaseB));

        aggregate.Decision.ShouldBe("FAIL");
        aggregate.Completeness.ShouldBe("incomplete");
        aggregate.Reasons.ShouldBe([ManualEvidenceRules.NotExecuted, ManualEvidenceRules.NotPassed]);
    }

    [Fact]
    public void BlockedSkipped_NotPass()
    {
        var revision = Revision(1, Results(CaseA, VersionA, "blocked", CaseB, VersionB, "skipped"));

        var aggregate = Evaluate([revision], Required(CaseA, CaseB));
        var skippedOnly = Evaluate([Revision(2, Results(CaseA, VersionA, "skipped"))], Required(CaseA));

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Reasons.ShouldBe([ManualEvidenceRules.NotPassed]);
        aggregate.Inputs.Revisions.Single().Reasons.ShouldBe([ManualEvidenceRules.NotPassed]);
        skippedOnly.Decision.ShouldBe("INCONCLUSIVE");
        skippedOnly.Reasons.ShouldBe([ManualEvidenceRules.NotPassed]);
    }

    [Fact]
    public void UnknownStatus_NotPass()
    {
        var aggregate = Evaluate([Revision(1, Results(CaseA, VersionA, "deferred"))], Required(CaseA));

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Reasons.ShouldBe([ManualEvidenceRules.NotPassed]);
    }

    [Fact]
    public void NullStatus_IsNotExecuted()
    {
        var aggregate = Evaluate([Revision(1, Results(CaseA, VersionA, null))], Required(CaseA));

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Completeness.ShouldBe("incomplete");
        aggregate.Reasons.ShouldBe([ManualEvidenceRules.NotExecuted]);
    }

    [Fact]
    public void NotExecuted_Inconclusive()
    {
        var absent = Evaluate([Revision(1, Results(CaseA, VersionA, "passed"))], Required(CaseA, CaseB));
        var noResults = Evaluate([Revision(1, results: [])], Required(CaseA));

        absent.Decision.ShouldBe("INCONCLUSIVE");
        absent.Completeness.ShouldBe("incomplete");
        absent.Reasons.ShouldBe([ManualEvidenceRules.NotExecuted]);
        noResults.Decision.ShouldBe("INCONCLUSIVE");
        noResults.Completeness.ShouldBe("incomplete");
        noResults.Reasons.ShouldBe([ManualEvidenceRules.NotExecuted]);
    }

    [Fact]
    public void NullVersionPin_NeverSatisfied()
    {
        var required = new ManualRequiredCases(true, false, [new ManualRequiredCase(CaseA, null)]);

        var aggregate = Evaluate([Revision(1, Results(CaseA, VersionA, "passed"))], required);

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Completeness.ShouldBe("incomplete");
        aggregate.Reasons.ShouldBe([ManualEvidenceRules.NotExecuted]);
        aggregate.Inputs.Revisions.Single().Status.ShouldBe("superseded");
    }

    [Fact]
    public void ZeroRequiredCases_Inconclusive()
    {
        var explicitEmpty = Evaluate([Revision(1, Results(CaseA, VersionA, "passed"))], new ManualRequiredCases(true, false, []));
        var derivedEmpty = Evaluate([Revision(1, results: [])]);

        explicitEmpty.Decision.ShouldBe("INCONCLUSIVE");
        explicitEmpty.Completeness.ShouldBe("incomplete");
        explicitEmpty.Reasons.ShouldBe([ManualEvidenceRules.NotExecuted]);
        derivedEmpty.Decision.ShouldBe("INCONCLUSIVE");
        derivedEmpty.Completeness.ShouldBe("incomplete");
        derivedEmpty.Reasons.ShouldBe([ManualEvidenceRules.NotExecuted]);
    }

    [Fact]
    public void SelectorUnresolved_NeverPass()
    {
        var required = new ManualRequiredCases(false, false, [new ManualRequiredCase(CaseA, VersionA)]);

        var aggregate = Evaluate([Revision(1, Results(CaseA, VersionA, "passed"))], required);

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Completeness.ShouldBe("incomplete");
        aggregate.Reasons.ShouldBe([ManualEvidenceRules.NotExecuted]);
        aggregate.Inputs.SelectorResolved.ShouldBeFalse();
    }

    [Fact]
    public void AllPassed_Passes_AndCountsTheRevision()
    {
        var revision = Revision(1, Results(CaseA, VersionA, "passed", CaseB, VersionB, "passed"));

        var aggregate = Evaluate([revision], Required(CaseA, CaseB), "sha256:selector");

        aggregate.Decision.ShouldBe("PASS");
        aggregate.Completeness.ShouldBe("complete");
        aggregate.Reasons.ShouldBeEmpty();
        aggregate.Inputs.SelectorHash.ShouldBe("sha256:selector");
        aggregate.Inputs.Revisions.Single().Status.ShouldBe("counted");
        aggregate.Inputs.Revisions.Single().Reasons.ShouldBeEmpty();
    }

    // ---- component hash filter ------------------------------------------------------

    [Fact]
    public void ComponentsChanged_Mismatch()
    {
        var revision = Revision(1, Results(CaseA, VersionA, "passed"), hash: "sha256:other-components");

        var aggregate = Evaluate([revision], Required(CaseA));

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Completeness.ShouldBe("incomplete");
        aggregate.Reasons.ShouldBe([ManualEvidenceRules.Missing, ManualEvidenceRules.ReleaseMismatch]);
        aggregate.Inputs.Revisions.Single().Status.ShouldBe("mismatch");
        aggregate.Inputs.Revisions.Single().Reasons.ShouldBe([ManualEvidenceRules.ReleaseMismatch]);
    }

    [Fact]
    public void MismatchedFailure_NotCounted()
    {
        var passing = Revision(1, Results(CaseA, VersionA, "passed"));
        var failing = Revision(2, Results(CaseA, VersionA, "failed"), hash: "sha256:other-components");

        var aggregate = Evaluate([passing, failing], Required(CaseA));

        aggregate.Decision.ShouldBe("PASS");
        aggregate.Reasons.ShouldBeEmpty();
        aggregate.Inputs.Revisions.Select(r => r.Status).ShouldBe(["counted", "mismatch"]);
        aggregate.Inputs.Revisions[1].Reasons.ShouldBe([ManualEvidenceRules.ReleaseMismatch]);
    }

    [Fact]
    public void NullComponentsHash_Mismatch()
    {
        var aggregate = Evaluate([Revision(1, Results(CaseA, VersionA, "passed"), hash: null)], Required(CaseA));

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Reasons.ShouldBe([ManualEvidenceRules.Missing, ManualEvidenceRules.ReleaseMismatch]);
    }

    // ---- unreadable revision and missing revision ------------------------------------

    [Fact]
    public void UnreadableRevision_BlocksPass()
    {
        var readable = Revision(1, Results(CaseA, VersionA, "passed"));
        var unreadable = Unreadable(200, Earlier.AddHours(1));

        var aggregate = Evaluate([readable, unreadable], Required(CaseA));

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Completeness.ShouldBe("incomplete");
        aggregate.Reasons.ShouldBe([ManualEvidenceRules.NotExecuted]);
        aggregate.Inputs.Revisions.Select(r => r.Status).ShouldBe(["counted", "mismatch"]);
        aggregate.Inputs.Revisions[1].Reasons.ShouldBe([ManualEvidenceRules.NotExecuted]);
    }

    [Fact]
    public void UnreadableRevision_FailureStillFails()
    {
        var failing = Revision(1, Results(CaseA, VersionA, "failed"));
        var unreadable = Unreadable(200, Earlier.AddHours(1));

        var aggregate = Evaluate([failing, unreadable], Required(CaseA, CaseB));

        aggregate.Decision.ShouldBe("FAIL");
        aggregate.Reasons.ShouldBe([ManualEvidenceRules.NotExecuted, ManualEvidenceRules.NotPassed]);
    }

    [Fact]
    public void NoRevisions_Missing()
    {
        var aggregate = Evaluate([], Required(CaseA));

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Completeness.ShouldBe("incomplete");
        aggregate.Reasons.ShouldBe([ManualEvidenceRules.Missing]);
        aggregate.Inputs.Revisions.ShouldBeEmpty();
    }

    // ---- latest-closed winner and tie ------------------------------------------

    [Fact]
    public void LatestClosedRunWins()
    {
        var older = Revision(1, Results(CaseA, VersionA, "passed"), hours: 0);
        var newer = Revision(2, Results(CaseA, VersionA, "failed"), hours: 1);

        var forward = Evaluate([older, newer], Required(CaseA));
        var reversed = Evaluate([newer, older], Required(CaseA));

        forward.Decision.ShouldBe("FAIL");
        forward.Reasons.ShouldBe([ManualEvidenceRules.NotPassed]);
        forward.Inputs.Revisions.Select(r => r.Status).ShouldBe(["superseded", "counted"]);
        reversed.Decision.ShouldBe(forward.Decision);
        reversed.Reasons.ShouldBe(forward.Reasons);
        RevisionShape(reversed).ShouldBe(RevisionShape(forward));
    }

    [Fact]
    public void TieBreak_ByRevisionId()
    {
        // The higher revision id is the later one at the same close time, in either input order.
        var lower = Revision(1, Results(CaseA, VersionA, "passed"), hours: 1);
        var higher = Revision(2, Results(CaseA, VersionA, "failed"), hours: 1);

        var forward = Evaluate([lower, higher], Required(CaseA));
        var reversed = Evaluate([higher, lower], Required(CaseA));

        forward.Decision.ShouldBe("FAIL");
        forward.Inputs.Revisions.Select(r => r.ManualRunId).ShouldBe([lower.ManualRunId, higher.ManualRunId]);
        forward.Inputs.Revisions.Select(r => r.Status).ShouldBe(["superseded", "counted"]);
        RevisionShape(reversed).ShouldBe(RevisionShape(forward));
    }

    [Fact]
    public void TieBreak_OrdersByUuidBytes()
    {
        // A high first byte sorts after a low one bytewise; Guid.CompareTo, which reads the first field signed, reverses them.
        var low = Revision(1, Results(CaseA, VersionA, "passed"), hours: 1, revisionId: Guid.Parse("7f000000-0000-7000-8000-000000000001"));
        var high = Revision(2, Results(CaseA, VersionA, "failed"), hours: 1, revisionId: Guid.Parse("80000000-0000-7000-8000-000000000001"));

        var aggregate = Evaluate([high, low], Required(CaseA));

        aggregate.Decision.ShouldBe("FAIL");
        aggregate.Inputs.Revisions.Select(r => r.RevisionId).ShouldBe([low.RevisionId, high.RevisionId]);
        aggregate.Inputs.Revisions.Select(r => r.Status).ShouldBe(["superseded", "counted"]);
    }

    [Fact]
    public void InputOrder_DoesNotMatter()
    {
        var first = Revision(1, Results(CaseA, VersionA, "passed", CaseB, VersionB, "passed"), hours: 0);
        var second = Revision(2, Results(CaseB, VersionB, "failed"), hours: 2);
        var third = Revision(3, Results(CaseA, VersionA, "blocked"), hours: 1);

        var forward = Evaluate([first, second, third]);
        var reversed = Evaluate([third, second, first]);

        forward.Decision.ShouldBe("FAIL");
        forward.Inputs.RequiredCases.Select(c => c.CaseId).ShouldBe([CaseA, CaseB]);
        forward.Inputs.RequiredCases.ShouldBe(reversed.Inputs.RequiredCases);
        RevisionShape(forward).ShouldBe(RevisionShape(reversed));
        forward.Reasons.ShouldBe(reversed.Reasons);
    }

    // ---- required set derivation and revision statuses -----------------------------------

    [Fact]
    public void NoSelector_PinsTheLatestVersionOfEachCase()
    {
        var passedOldVersion = Revision(1, Results(CaseA, VersionA, "passed"), hours: 0);
        var atNewVersion = Revision(2, Results(CaseA, VersionA, "passed", CaseA, VersionB, null), hours: 1);

        var aggregate = Evaluate([passedOldVersion, atNewVersion]);

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Completeness.ShouldBe("incomplete");
        aggregate.Inputs.RequiredCases.Single().VersionId.ShouldBe(VersionB);
        aggregate.Reasons.ShouldBe([ManualEvidenceRules.NotExecuted]);
    }

    [Fact]
    public void SupersededRevision_HasNoReasons()
    {
        var passing = Revision(1, Results(CaseA, VersionA, "passed"), hours: 0);
        var failing = Revision(2, Results(CaseA, VersionA, "failed"), hours: 1);

        var aggregate = Evaluate([passing, failing], Required(CaseA));

        aggregate.Inputs.Revisions[0].Status.ShouldBe("superseded");
        aggregate.Inputs.Revisions[0].Reasons.ShouldBeEmpty();
        aggregate.Inputs.Revisions[1].Status.ShouldBe("counted");
        aggregate.Inputs.Revisions[1].Reasons.ShouldBe([ManualEvidenceRules.NotPassed]);
    }

    // ---- bounds --------------------------------------------------------------------------

    [Fact]
    public void Exceeded_Shape()
    {
        var aggregate = ManualEvidenceRules.Exceeded("sha256:selector");

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Completeness.ShouldBe("incomplete");
        aggregate.Reasons.ShouldBe([ReleaseAggregationRules.BoundExceeded]);
        aggregate.Inputs.BoundExceeded.ShouldBeTrue();
        aggregate.Inputs.SelectorHash.ShouldBe("sha256:selector");
        aggregate.Inputs.RequiredCases.ShouldBeEmpty();
        aggregate.Inputs.Revisions.ShouldBeEmpty();
    }

    [Fact]
    public void RequiredExceeded_IsBoundExceeded()
    {
        var aggregate = Evaluate([Revision(1, Results(CaseA, VersionA, "passed"))], new ManualRequiredCases(true, true, []));

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Reasons.ShouldBe([ReleaseAggregationRules.BoundExceeded]);
        aggregate.Inputs.BoundExceeded.ShouldBeTrue();
    }

    [Fact]
    public void TooManyDistinctCases_WithoutSelector_IsBoundExceeded()
    {
        var results = Enumerable.Range(0, ManualEvidenceRules.MaxRequiredCases + 1)
            .Select(i => new ManualCaseResult(Id(100 + i), Id(1000 + i), "passed"))
            .ToArray();

        var aggregate = Evaluate([Revision(1, results: results)]);

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Reasons.ShouldBe([ReleaseAggregationRules.BoundExceeded]);
        aggregate.Inputs.BoundExceeded.ShouldBeTrue();
        aggregate.Inputs.RequiredCases.ShouldBeEmpty();
    }

    [Fact]
    public void ManyRevisions_AreAllConsidered()
    {
        var revisions = Enumerable.Range(0, ManualEvidenceRules.MaxRevisions)
            .Select(i => Revision(i, Results(CaseA, VersionA, i == 0 ? "passed" : null), hours: i / 60))
            .ToList();

        var aggregate = Evaluate(revisions, Required(CaseA));

        aggregate.Decision.ShouldBe("INCONCLUSIVE");
        aggregate.Inputs.Revisions.Count.ShouldBe(ManualEvidenceRules.MaxRevisions);
    }

    // ---- combine under release_evidence=both ----------------------------------------

    [Theory]
    [InlineData("PASS", "PASS", "PASS")]
    [InlineData("PASS", "INCONCLUSIVE", "INCONCLUSIVE")]
    [InlineData("PASS", "FAIL", "FAIL")]
    [InlineData("INCONCLUSIVE", "PASS", "INCONCLUSIVE")]
    [InlineData("INCONCLUSIVE", "INCONCLUSIVE", "INCONCLUSIVE")]
    [InlineData("INCONCLUSIVE", "FAIL", "FAIL")]
    [InlineData("FAIL", "PASS", "FAIL")]
    [InlineData("FAIL", "INCONCLUSIVE", "FAIL")]
    [InlineData("FAIL", "FAIL", "FAIL")]
    public void Both_Matrix(string automatedDecision, string manualDecision, string expected)
    {
        var policyId = Id(77);
        var component = new ComponentEvaluation("api", Id(3), 1, "evaluated", automatedDecision, []);
        var automated = new ReleaseAggregate(
            policyId, [component], automatedDecision == "PASS" ? "complete" : "incomplete", automatedDecision, []);
        var manual = ManualAggregate(manualDecision);

        var combined = ManualEvidenceRules.Combine(automated, manual);

        combined.Decision.ShouldBe(expected);
        combined.PolicyRevisionId.ShouldBe(policyId);
        combined.Components.Single().ShouldBeSameAs(component);
        // A blocked manual case still counts as executed, so the manual side is complete in all three decisions.
        combined.Completeness.ShouldBe(automatedDecision == "PASS" ? "complete" : "incomplete");
    }

    [Fact]
    public void ManualPass_DoesNotHideAutomatedGap()
    {
        // An automated side missing a bound component is inconclusive and incomplete; a manual pass cannot rescue it.
        var automated = new ReleaseAggregate(
            Id(77),
            [new ComponentEvaluation("api", null, null, "missing", null, [ReleaseAggregationRules.RunUnbound])],
            "incomplete",
            "INCONCLUSIVE",
            [ReleaseAggregationRules.RunUnbound]);
        var manual = ManualAggregate("PASS");
        manual.Decision.ShouldBe("PASS");

        var combined = ManualEvidenceRules.Combine(automated, manual);

        combined.Decision.ShouldBe("INCONCLUSIVE");
        combined.Completeness.ShouldBe("incomplete");
        combined.Reasons.ShouldBe([ReleaseAggregationRules.RunUnbound]);
        combined.Components.ShouldBeSameAs(automated.Components);
    }

    [Fact]
    public void Combine_UnionsReasonsSortedDistinct()
    {
        var automated = new ReleaseAggregate(Id(77), [], "incomplete", "FAIL", ["zz_reason", "aa_reason"]);

        var combined = ManualEvidenceRules.Combine(automated, ManualAggregate("FAIL"));

        combined.Decision.ShouldBe("FAIL");
        combined.Reasons.ShouldBe(["aa_reason", ManualEvidenceRules.NotPassed, "zz_reason"]);
    }

    // ---- builders ------------------------------------------------------------------------

    private static Guid Id(int n) => Guid.Parse($"0190a000-0000-7000-8000-{n:D12}");

    private static ManualCaseResult[] Results(Guid caseId, Guid versionId, string? status) => [new(caseId, versionId, status)];

    private static ManualCaseResult[] Results(
        Guid firstCase, Guid firstVersion, string? firstStatus,
        Guid secondCase, Guid secondVersion, string? secondStatus) =>
        [new(firstCase, firstVersion, firstStatus), new(secondCase, secondVersion, secondStatus)];

    private static ManualEvidenceRevision Revision(
        int n,
        ManualCaseResult[]? results = null,
        int hours = 0,
        string? hash = ReleaseHash,
        Guid? revisionId = null) =>
        new(revisionId ?? Id(n), Id(10 + n), hash, $"sha256:content-{n}", Earlier.AddHours(hours), true, results ?? []);

    private static ManualEvidenceRevision Unreadable(int n, DateTimeOffset closedAt) =>
        new(Id(n), Id(10 + n), ReleaseHash, $"sha256:content-{n}", closedAt, false, []);

    private static string[] RevisionShape(ManualAggregate aggregate) =>
        [.. aggregate.Inputs.Revisions.Select(r => $"{r.RevisionId}|{r.Status}|{string.Join(",", r.Reasons)}")];

    private static ManualRequiredCases Required(params Guid[] cases) =>
        new(true, false, [.. cases.Select(id => new ManualRequiredCase(id, id == CaseA ? VersionA : VersionB))]);

    private static ManualAggregate ManualAggregate(string decision) =>
        Evaluate(
            [Revision(1, Results(CaseA, VersionA, decision switch { "PASS" => "passed", "FAIL" => "failed", _ => "blocked" }))],
            Required(CaseA));

    private static ManualAggregate Evaluate(
        IReadOnlyList<ManualEvidenceRevision> revisions,
        ManualRequiredCases? required = null,
        string? selectorHash = null) =>
        ManualEvidenceRules.Evaluate(ReleaseHash, revisions, required, selectorHash);
}
