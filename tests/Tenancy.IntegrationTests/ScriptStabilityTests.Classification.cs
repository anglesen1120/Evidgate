using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Orchestrator.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The pure stability rules: one pinned run's classification and the activation policy, without a database.
/// </summary>
public sealed partial class ScriptStabilityTests
{
    private static readonly DateTimeOffset ApprovedAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AfterApproval = ApprovedAt.AddMinutes(5);
    private static readonly Guid EnvRevision = Guid.Parse("00000000-0000-7000-8000-0000000000e1");
    private static readonly Guid CaseRevision = Guid.Parse("00000000-0000-7000-8000-0000000000c1");
    private static readonly Guid EvidenceRevision = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly Guid LinkedCase = Guid.Parse("00000000-0000-7000-8000-0000000000b1");
    private const string ApprovedHash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string ForeignHash = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static ScriptRevisionFacts Revision(Guid? testCaseId = null, string? hash = null) =>
        new(hash ?? ApprovedHash, testCaseId ?? LinkedCase, ApprovedAt);

    private static ScriptRunFacts GreenRun() => new(
        Guid.Parse("00000000-0000-7000-8000-000000000001"),
        false,
        EvidenceRevision,
        1,
        AfterApproval,
        "ci",
        "abcdef0",
        EnvRevision,
        """{"web":"1.0"}""",
        CaseRevision,
        1,
        Required: 2,
        PassedFirst: 2,
        PassedLater: 0,
        AttemptNo: 1);

    private static ScriptStabilityDecision Classify(
        ScriptRunFacts? facts,
        string state = "draft",
        string? pinHash = null,
        ScriptRevisionFacts? revision = null) =>
        ScriptStabilityClassifier.Classify(state, pinHash ?? ApprovedHash, revision ?? Revision(), facts);

    private static void AssertExcluded(ScriptStabilityDecision decision, string reason)
    {
        decision.Action.ShouldBe(ScriptPendingAction.Write);
        var evidence = decision.Evidence.ShouldNotBeNull();
        evidence.Outcome.ShouldBe("excluded");
        evidence.Reason.ShouldBe(reason);
    }

    [Fact]
    public void Canceled_DeletesPendingWithoutARow()
    {
        var decision = Classify(GreenRun() with { Canceled = true });

        decision.Action.ShouldBe(ScriptPendingAction.Delete);
        decision.Evidence.ShouldBeNull();
    }

    [Fact]
    public void NotFinal_KeepsPending()
    {
        var decision = Classify(GreenRun() with { FinishedAt = null });

        decision.Action.ShouldBe(ScriptPendingAction.Keep);
        decision.Evidence.ShouldBeNull();
    }

    [Fact]
    public void MissingFacts_KeepsPending()
    {
        var decision = ScriptStabilityClassifier.Classify("draft", ApprovedHash, Revision(), null);

        decision.Action.ShouldBe(ScriptPendingAction.Keep);
        decision.Evidence.ShouldBeNull();
    }

    [Fact]
    public void RetiredScript_ExcludesEvenACountedRun()
    {
        AssertExcluded(Classify(GreenRun(), state: "retired"), "script_retired");
        AssertExcluded(Classify(GreenRun() with { Origin = "local" }, state: "retired"), "script_retired");
    }

    [Fact]
    public void LocalAndUnknownOrigins_AreExcluded()
    {
        foreach (var origin in new[] { "local", "unknown" })
        {
            var decision = Classify(GreenRun() with { Origin = origin });
            AssertExcluded(decision, "origin_not_ci");
            decision.Evidence!.RunOrigin.ShouldBe(origin);
        }
    }

    [Fact]
    public void ForeignHash_IsHashMismatch()
    {
        AssertExcluded(Classify(GreenRun(), pinHash: ForeignHash), "hash_mismatch");
        AssertExcluded(Classify(GreenRun(), revision: Revision(hash: ForeignHash)), "hash_mismatch");
    }

    [Fact]
    public void NoLinkedCase_IsExcluded()
    {
        AssertExcluded(Classify(GreenRun(), revision: Revision() with { TestCaseId = null }), "no_linked_case");
    }

    [Fact]
    public void CaseNotRun_IsExcluded()
    {
        var facts = GreenRun() with { Required = 0, PassedFirst = 0, PassedLater = 0, AttemptNo = null };
        AssertExcluded(Classify(facts), "case_not_run");
    }

    [Fact]
    public void MissingTestCommit_IsBuildIncomplete()
    {
        AssertExcluded(Classify(GreenRun() with { TestCommit = null }), "build_incomplete");
        AssertExcluded(Classify(GreenRun() with { TestCommit = string.Empty }), "build_incomplete");
    }

    [Fact]
    public void MissingEnvironmentRevision_IsBuildIncomplete()
    {
        AssertExcluded(Classify(GreenRun() with { EnvironmentRevisionId = null }), "build_incomplete");
    }

    [Fact]
    public void EmptyComponents_IsBuildIncomplete()
    {
        AssertExcluded(Classify(GreenRun() with { ComponentsJson = "{}" }), "build_incomplete");
        AssertExcluded(Classify(GreenRun() with { ComponentsJson = " { } " }), "build_incomplete");
    }

    [Fact]
    public void MissingCaseRevision_IsBuildIncomplete()
    {
        AssertExcluded(Classify(GreenRun() with { CaseRevisionId = null }), "build_incomplete");
    }

    [Fact]
    public void MultipleCaseRevisions_IsBuildIncomplete()
    {
        AssertExcluded(Classify(GreenRun() with { CaseRevisions = 2 }), "build_incomplete");
    }

    [Fact]
    public void BeforeApproval_ExcludesTheEqualInstant()
    {
        AssertExcluded(Classify(GreenRun() with { FinishedAt = ApprovedAt }), "before_approval");
        AssertExcluded(Classify(GreenRun() with { FinishedAt = ApprovedAt.AddTicks(-1) }), "before_approval");

        var after = Classify(GreenRun() with { FinishedAt = ApprovedAt.AddTicks(1) });
        after.Action.ShouldBe(ScriptPendingAction.Write);
        after.Evidence!.Outcome.ShouldBe("green");
    }

    [Theory]
    [InlineData("ci")]
    [InlineData("local")]
    public void ComponentNumberPastDoubleRange_IsExcluded_NotThrown(string origin)
    {
        var decision = Classify(GreenRun() with { Origin = origin, ComponentsJson = "{\"api\": 1e400}" });

        decision.Action.ShouldBe(ScriptPendingAction.Write);
        decision.Evidence.ShouldNotBeNull().ComponentsHash.ShouldBeNull();
        AssertExcluded(decision, origin == "ci" ? "build_incomplete" : "origin_not_ci");
    }

    [Fact]
    public void ForkRun_IsExcluded()
    {
        AssertExcluded(Classify(GreenRun() with { IsFork = true }), "fork_run");
    }

    [Fact]
    public void RerunOfFailedExecutionsIsNeverAFirstAttemptGreen()
    {
        Classify(GreenRun() with { PartialRerun = true }).Evidence.ShouldNotBeNull().Outcome.ShouldBe("retry_green");
    }

    [Fact]
    public void GreenRetryGreenAndRed()
    {
        var rows = new (int Required, int PassedFirst, int PassedLater, string Expected)[]
        {
            (2, 2, 0, "green"),
            (2, 1, 1, "retry_green"),
            (3, 2, 1, "retry_green"),
            (2, 1, 0, "red"),
            (2, 0, 1, "red"),
            (2, 0, 0, "red"),
        };
        foreach (var row in rows)
        {
            var facts = GreenRun() with
            {
                Required = row.Required,
                PassedFirst = row.PassedFirst,
                PassedLater = row.PassedLater,
            };
            var decision = Classify(facts);
            decision.Action.ShouldBe(ScriptPendingAction.Write);
            var evidence = decision.Evidence.ShouldNotBeNull();
            evidence.Outcome.ShouldBe(row.Expected, $"{row}");
            evidence.Reason.ShouldBeNull();
        }
    }

    [Fact]
    public void ComponentsHash_IsTheCanonicalDigestOfTheStoredMap()
    {
        var first = ScriptStabilityClassifier.ComponentsHashOf("""{"b":2,"a":1}""");
        var reordered = ScriptStabilityClassifier.ComponentsHashOf("""{"a":1,"b":2}""");

        first.ShouldNotBeNull();
        first.ShouldStartWith("sha256:");
        first.ShouldBe(reordered);
        ScriptStabilityClassifier.ComponentsHashOf("{}").ShouldBeNull();
        ScriptStabilityClassifier.ComponentsHashOf(null).ShouldBeNull();
        ScriptStabilityClassifier.ComponentsHashOf(" ").ShouldBeNull();

        var decision = Classify(GreenRun() with { ComponentsJson = """{"b":2,"a":1}""" });
        var evidence = decision.Evidence.ShouldNotBeNull();
        evidence.ComponentsHash.ShouldBe(first);
        evidence.CaseRevisionId.ShouldBe(CaseRevision);
        evidence.EnvironmentRevisionId.ShouldBe(EnvRevision);
        evidence.AttemptNo.ShouldBe(1);
    }
}
