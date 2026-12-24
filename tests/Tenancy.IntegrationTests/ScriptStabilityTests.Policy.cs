using Evidgate.Modules.Authoring.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ScriptStabilityTests
{
    private const string BuildHash = "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
    private static readonly ScriptBuild BuildA = new("abcdef0", EnvRevision, BuildHash, CaseRevision);
    private static readonly ScriptBuild BuildB = new("abcdef1", EnvRevision, BuildHash, CaseRevision);
    private static readonly ScriptBuild BuildC = new("abcdef0", EnvRevision, "sha256:dddd" + new string('d', 59), CaseRevision);

    private static ScriptStabilityRun Green(ScriptBuild? build = null) => new(true, build ?? BuildA);

    private static ScriptStabilityRun Red(ScriptBuild? build = null) => new(false, build ?? BuildA);

    private static ScriptStabilityVerdict Evaluate(string state, bool activatable, params ScriptStabilityRun[] history) =>
        ScriptStabilityPolicy.Evaluate(state, activatable, history);

    [Fact]
    public void ActivationGate()
    {
        var active = Evaluate("draft", true, Green(), Green(), Green());
        active.State.ShouldBe("active");
        active.Greens.ShouldBe(3);
        active.Signal.ShouldBe("stable");

        var twoGreens = Evaluate("draft", true, Green(), Green());
        twoGreens.State.ShouldBe("draft");
        twoGreens.Greens.ShouldBe(2);
        twoGreens.Signal.ShouldBe("insufficient");

        var twoBuilds = Evaluate("draft", true, Green(BuildA), Green(BuildA), Green(BuildB), Green(BuildB));
        twoBuilds.State.ShouldBe("draft");
        twoBuilds.Greens.ShouldBe(2);

        var unapproved = Evaluate("draft", false, Green(), Green(), Green());
        unapproved.State.ShouldBe("draft");

        var flakyWithoutRevision = Evaluate("flaky", false, Green(), Green(), Green());
        flakyWithoutRevision.State.ShouldBe("active");

        var activeStaysActive = Evaluate("active", true, Green(), Green(), Green());
        activeStaysActive.State.ShouldBe("active");

        var redOnActive = Evaluate("active", true, Green(), Red());
        redOnActive.State.ShouldBe("flaky");
        redOnActive.Greens.ShouldBe(0);
    }

    [Fact]
    public void AnActivationStreakOutOfTheWindowDoesNotTurnAnActiveScriptFlaky()
    {
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var history = new List<ScriptStabilityRun>
        {
            Green(BuildA) with { KnownAt = start },
            Red(BuildB) with { KnownAt = start.AddMinutes(1) },
            Green(BuildA) with { KnownAt = start.AddMinutes(2) },
            Green(BuildA) with { KnownAt = start.AddMinutes(3) },
        };
        var activatedAt = start.AddMinutes(4);
        ScriptStabilityPolicy.Evaluate("draft", true, history).State.ShouldBe("active");

        // One run per commit after that, then the window drops the oldest green of the activating build.
        for (var i = 0; i < ScriptStabilityPolicy.HistoryWindow - 3; i++)
        {
            history.Add(Green(BuildA with { TestCommit = "c" + i }) with { KnownAt = start.AddMinutes(5 + i) });
        }

        var window = history.TakeLast(ScriptStabilityPolicy.HistoryWindow).ToList();
        ScriptStabilityPolicy.Evaluate("active", true, window, activatedAt).State.ShouldBe("active");

        window.Add(Red(BuildC) with { KnownAt = start.AddDays(1) });
        ScriptStabilityPolicy.Evaluate("active", true, window, activatedAt).State.ShouldBe("flaky");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARedKnownOnlyAfterActivationMakesTheScriptFlakyWhereverItsRunFinished(bool laterGreen)
    {
        var activatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var history = new List<ScriptStabilityRun>
        {
            Green(BuildA) with { KnownAt = activatedAt.AddMinutes(-3) },
            Green(BuildA) with { KnownAt = activatedAt.AddMinutes(-2) },
            Red(BuildA) with { KnownAt = activatedAt.AddMinutes(1) },
        };
        if (laterGreen)
        {
            history.Add(Green(BuildA) with { KnownAt = activatedAt.AddMinutes(2) });
        }

        ScriptStabilityPolicy.Evaluate("active", true, history, activatedAt).State.ShouldBe("flaky");
    }

    [Fact]
    public void RetryIsFlaky()
    {
        var retry = new ScriptStabilityRun(false, BuildA);

        var fromActive = Evaluate("active", true, Green(), retry);
        fromActive.State.ShouldBe("flaky");
        fromActive.Greens.ShouldBe(0);

        var fromFlaky = Evaluate("flaky", true, Green(), Green(), retry);
        fromFlaky.State.ShouldBe("flaky");
        fromFlaky.Greens.ShouldBe(0);

        var fromDraft = Evaluate("draft", true, Green(), Green(), retry);
        fromDraft.State.ShouldBe("draft");
        fromDraft.Greens.ShouldBe(0);

        var retryNeverActivates = Evaluate("draft", true, retry, retry, retry);
        retryNeverActivates.State.ShouldBe("draft");
        retryNeverActivates.Greens.ShouldBe(0);
    }

    [Fact]
    public void MixedBuildExcluded()
    {
        var mixed = Evaluate("draft", true, Green(BuildA), Green(BuildA), Green(BuildB));
        mixed.State.ShouldBe("draft");
        mixed.Greens.ShouldBe(2);
        mixed.Signal.ShouldBe("insufficient", "the newest run's build has one green run");

        var otherBuildFailureDoesNotResetA = Evaluate("draft", true, Green(BuildA), Green(BuildA), Red(BuildB), Green(BuildA));
        otherBuildFailureDoesNotResetA.State.ShouldBe("active");
        otherBuildFailureDoesNotResetA.Greens.ShouldBe(3);

        var componentsDiffer = Evaluate("draft", true, Green(BuildA), Green(BuildA), Green(BuildC));
        componentsDiffer.State.ShouldBe("draft");
        componentsDiffer.Greens.ShouldBe(2);
    }

    [Fact]
    public void NoEdgeBackToDraft()
    {
        foreach (var state in new[] { "active", "flaky", "retired" })
        {
            foreach (var history in new[]
            {
                new[] { Red(), Red(), Red() },
                new[] { Green(), Green(), Green() },
                Array.Empty<ScriptStabilityRun>(),
            })
            {
                var verdict = ScriptStabilityPolicy.Evaluate(state, true, history);
                verdict.State.ShouldNotBe("draft", $"state {state}");
            }
        }

        Evaluate("draft", true, Red(), Red()).State.ShouldBe("draft");
        Evaluate("draft", false, Green(), Green(), Green()).State.ShouldBe("draft");
    }

    [Fact]
    public void LocalRunNeverCounts()
    {
        var local = GreenRun() with { Origin = "local" };
        var decision = ScriptStabilityClassifier.Classify("draft", ApprovedHash, Revision(), local);
        decision.Action.ShouldBe(ScriptPendingAction.Write);
        var evidence = decision.Evidence.ShouldNotBeNull();
        evidence.Outcome.ShouldBe("excluded");
        evidence.Reason.ShouldBe("origin_not_ci");

        var unknown = GreenRun() with { Origin = "unknown" };
        var unknownDecision = ScriptStabilityClassifier.Classify("draft", ApprovedHash, Revision(), unknown);
        var unknownEvidence = unknownDecision.Evidence.ShouldNotBeNull();
        unknownEvidence.Outcome.ShouldBe("excluded");
        unknownEvidence.Reason.ShouldBe("origin_not_ci");
    }

    [Fact]
    public void OldGreensBeforeFailureDoNotCount()
    {
        var verdict = Evaluate(
            "active", true, Green(), Green(), Red(), Green(), Green());
        verdict.State.ShouldBe("flaky");
        verdict.Greens.ShouldBe(2);

        var cleared = Evaluate(
            "active", true, Green(), Green(), Red(), Green(), Green(), Green());
        cleared.State.ShouldBe("active");
        cleared.Greens.ShouldBe(3);
        cleared.Signal.ShouldBe("stable");
    }

    [Fact]
    public void RetiredUnchanged()
    {
        Evaluate("retired", true, Green(), Green(), Green()).State.ShouldBe("retired");
        Evaluate("retired", true, Red(), Red()).State.ShouldBe("retired");
        Evaluate("retired", true).State.ShouldBe("retired");
    }

    [Fact]
    public void WindowAndExclusions()
    {
        var none = Evaluate("draft", true);
        none.Signal.ShouldBe("no_evidence");
        none.Build.ShouldBeNull();
        none.Greens.ShouldBe(0);

        Evaluate("draft", true, Green()).Signal.ShouldBe("insufficient");
        Evaluate("draft", true, Green(), Green()).Signal.ShouldBe("insufficient");

        var stable = Evaluate("draft", true, Green(), Green(), Green());
        stable.Signal.ShouldBe("stable");
        stable.Build.ShouldBe(BuildA);

        var redInWindow = Evaluate("draft", true, Green(), Green(), Red());
        redInWindow.Signal.ShouldBe("unstable");

        var retryInWindow = Evaluate("draft", true, Green(), new ScriptStabilityRun(false, BuildA), Green());
        retryInWindow.Signal.ShouldBe("unstable");

        var oldRedOutsideWindow = Evaluate("active", true, Red(), Green(), Green(), Green());
        oldRedOutsideWindow.Signal.ShouldBe("stable", "only the last three runs of the newest build are the window");
        oldRedOutsideWindow.State.ShouldBe("active");

        var newestBuildWindow = Evaluate("draft", true, Green(), Green(), Green(BuildA), Red(BuildB), Green(BuildB));
        newestBuildWindow.Signal.ShouldBe("unstable", "the window is the newest run's build");

        var newestBuildOne = Evaluate("draft", true, Green(), Green(), Green(), Green(BuildB));
        newestBuildOne.Signal.ShouldBe("insufficient");
        newestBuildOne.Build.ShouldBe(BuildB);
    }

    [Fact]
    public void ReEvaluatingOneHistoryChangesNothing()
    {
        var runs = new[] { Green(BuildA), Green(BuildB), Red(BuildA) };
        var histories = new List<ScriptStabilityRun[]> { Array.Empty<ScriptStabilityRun>() };
        for (var length = 0; length < 6; length++)
        {
            histories.AddRange(histories
                .Where(history => history.Length == length)
                .SelectMany(history => runs.Select(run => history.Append(run).ToArray()))
                .ToList());
        }

        foreach (var state in new[] { "draft", "active", "flaky", "retired" })
        {
            foreach (var history in histories)
            {
                var first = ScriptStabilityPolicy.Evaluate(state, true, history).State;
                ScriptStabilityPolicy.Evaluate(first, true, history).State.ShouldBe(
                    first,
                    $"from {state}: {string.Join(',', history.Select(run => run.Green ? "g" : "r"))}");
            }
        }
    }

    [Fact]
    public void ArrivalOrderIndependence()
    {
        var rows = new (DateTimeOffset FinishedAt, Guid RunId, ScriptStabilityRun Run)[]
        {
            (AfterApproval, Guid.Parse("00000000-0000-7000-8000-000000000001"), Green()),
            (AfterApproval.AddMinutes(1), Guid.Parse("00000000-0000-7000-8000-000000000002"), Green()),
            (AfterApproval.AddMinutes(2), Guid.Parse("00000000-0000-7000-8000-000000000003"), Red()),
            (AfterApproval.AddMinutes(3), Guid.Parse("00000000-0000-7000-8000-000000000004"), Green()),
            (AfterApproval.AddMinutes(4), Guid.Parse("00000000-0000-7000-8000-000000000005"), Green()),
        };

        var orders = new[]
        {
            rows,
            rows.Reverse().ToArray(),
            new[] { rows[2], rows[0], rows[4], rows[1], rows[3] },
            new[] { rows[3], rows[1], rows[4], rows[2], rows[0] },
        };
        var expected = ScriptStabilityPolicy.Evaluate("active", true, Ordered(rows)).State;
        expected.ShouldBe("flaky");
        foreach (var order in orders)
        {
            var verdict = ScriptStabilityPolicy.Evaluate("active", true, Ordered(order));
            verdict.State.ShouldBe(expected);
            verdict.Signal.ShouldBe("unstable");
            verdict.Greens.ShouldBe(2);
        }

        static ScriptStabilityRun[] Ordered(
            IEnumerable<(DateTimeOffset FinishedAt, Guid RunId, ScriptStabilityRun Run)> input) =>
            input.OrderBy(row => row.FinishedAt).ThenBy(row => row.RunId).Select(row => row.Run).ToArray();
    }
}
