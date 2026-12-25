using Architecture.Tests.Rules;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// Ranking signals order prior incidents for a reader and never decide anything: no production file outside the
/// contract, the ranker and the retrieval query may name <c>Similarity</c>, <c>RankClass</c> or the rank enum, and only
/// those, the store and the module registration may name the retrieval surface at all.
/// </summary>
public sealed class IncidentRankingBoundaryTests
{
    /// <summary>The smallest tree that still proves the scan reached the real sources.</summary>
    private const int MinimumScannedFiles = 400;


    [Fact]
    public void Real_Solution_Names_Ranking_Members_Only_In_The_AllowList()
    {
        var files = SolutionLayout.ProductionSources();

        files.Count.ShouldBeGreaterThanOrEqualTo(
            MinimumScannedFiles,
            $"only {files.Count} src/**/*.cs files were scanned; the build-output filter or the repo root is hiding the tree");

        var violations = IncidentRankingRules.FindRankingReferences(files);
        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));

        // Non-vacuity: the allow-listed files exist and really carry the members the rule exists for.
        var contract = files.Single(file => file.Path == IncidentRankingRules.ContractPath).Text;
        contract.ShouldContain("enum IncidentRankClass");
        contract.ShouldContain("IncidentRankClass RankClass");
        contract.ShouldContain("double Similarity");
        files.Single(file => file.Path == IncidentRankingRules.RankerPath).Text.ShouldContain("IncidentRankClass");
        files.Single(file => file.Path == IncidentRankingRules.QueryPath).Text.ShouldContain("ranked.Similarity");
    }

    [Fact]
    public void Ranking_Reference_Outside_The_AllowList_Is_A_Violation()
    {
        var violations = IncidentRankingRules.FindRankingReferences(
        [
            (IncidentRankingRules.QueryPath, "var row = ranked.Similarity; var rank = ranked.RankClass;"),
            ("src/Modules/Evidgate.Modules.Healing/Application/HealingOptInApprove.cs",
                "if (result.Similarity > 0.9) { approve(); }"),
            ("src/Modules/Evidgate.Modules.Healing/Application/GetIncident.cs",
                "var row = new RetrievedIncident(IncidentRankClass.SameLocator);"),
            ("src/Modules/Evidgate.Modules.Healing/Endpoints/IncidentEndpoints.cs",
                "var ordered = result.RankClass;"),
            ("src/Modules/Evidgate.Modules.Healing/Application/Reflected.cs",
                "var name = \"Similarity\";"),
            ("src/Modules/Evidgate.Modules.Healing/Application/Conditional.cs",
                "// the reference below is hidden from the compiler\n#if HIDDEN\nvar s = row.Similarity;\n#endif"),
            ("src/Modules/Evidgate.Modules.Healing/Application/Notes.cs",
                "// Similarity only orders results; this comment is not a reference.\ninternal static class Notes;"),
        ]);

        violations.ShouldContain(violation => violation.Contains("HealingOptInApprove.cs", StringComparison.Ordinal)
            && violation.Contains("Similarity", StringComparison.Ordinal));
        violations.ShouldContain(violation => violation.Contains("GetIncident.cs", StringComparison.Ordinal)
            && violation.Contains("IncidentRankClass", StringComparison.Ordinal));
        violations.ShouldContain(violation => violation.Contains("IncidentEndpoints.cs", StringComparison.Ordinal)
            && violation.Contains("RankClass", StringComparison.Ordinal));
        violations.ShouldContain(violation => violation.Contains("Reflected.cs", StringComparison.Ordinal));
        violations.ShouldContain(violation => violation.Contains("Conditional.cs", StringComparison.Ordinal)
            && violation.Contains("conditional text", StringComparison.Ordinal));
        violations.ShouldNotContain(violation => violation.Contains(IncidentRankingRules.QueryPath, StringComparison.Ordinal));
        violations.ShouldNotContain(violation => violation.Contains("Notes.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void Similarity_Grants_Nothing()
    {
        var files = SolutionLayout.ProductionSources();

        var violations = IncidentRankingRules.FindRetrievalReferences(files);
        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));

        // Non-vacuity: the retrieval surface really carries the names the rule looks for.
        var contract = files.Single(file => file.Path == IncidentRankingRules.ContractPath).Text;
        contract.ShouldContain("IRetrievalQuery");
        contract.ShouldContain("RetrievedIncident");
        contract.ShouldContain("RetrievalExplanation");

        // A permission-gated handler, the evaluator, and label paths that act on order or explanation are violations.
        var seeded = IncidentRankingRules.FindRetrievalReferences(
        [
            ("src/Modules/Evidgate.Modules.Healing/Application/HealingOptInApprove.cs",
                "[Permission(Permissions.HealingApprove)]\ninternal sealed class Approve { private IRetrievalQuery query; }"),
            ("src/Modules/Evidgate.Modules.Identity/Authorization/PermissionEvaluator.cs",
                "internal sealed class PermissionEvaluator : IPermissionEvaluator { private RetrievedIncident row; }"),
            ("src/Modules/Evidgate.Modules.Healing/Application/EvaluateIncidentRules.cs",
                "var copy = top[0].Explanation.Contains(RetrievalExplanation.SameFingerprint);"),
            ("src/Modules/Evidgate.Modules.Healing/Application/ApplyRepair.cs",
                "var first = IncidentRanker.Rank(subject, candidates, 1)[0];"),
            (IncidentRankingRules.QueryPath, "internal sealed class Query : IRetrievalQuery;"),
        ]);

        seeded.Count.ShouldBe(4);
        seeded.ShouldContain(violation => violation.Contains("HealingOptInApprove.cs", StringComparison.Ordinal));
        seeded.ShouldContain(violation => violation.Contains("PermissionEvaluator.cs", StringComparison.Ordinal));
        seeded.ShouldContain(violation => violation.Contains("EvaluateIncidentRules.cs", StringComparison.Ordinal));
        seeded.ShouldContain(violation => violation.Contains("ApplyRepair.cs", StringComparison.Ordinal));
    }
}
