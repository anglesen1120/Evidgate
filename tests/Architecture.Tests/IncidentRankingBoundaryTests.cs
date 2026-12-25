using Architecture.Tests.Rules;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// Ranking signals order prior incidents for a reader and never decide anything: no production file outside the
/// contract, the ranker and the retrieval query may name <c>Similarity</c>, <c>RankClass</c> or the rank enum, and a
/// permission-deciding file may name neither <c>IRetrievalQuery</c> nor <c>RetrievedIncident</c>.
/// </summary>
public sealed class IncidentRankingBoundaryTests
{
    /// <summary>The smallest tree that still proves the scan reached the real sources.</summary>
    private const int MinimumScannedFiles = 400;

    /// <summary>The permission-deciding tree is large: the Authorization folders and every gated handler or route.</summary>
    private const int MinimumPermissionDeciders = 50;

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

        IncidentRankingRules.FindRetrievalInPermissionDecisions(files)
            .ShouldBeEmpty(string.Join(Environment.NewLine, IncidentRankingRules.FindRetrievalInPermissionDecisions(files)));

        // Non-vacuity: the permission-deciding tree is discovered and the retrieval surface really carries both names.
        var deciders = files.Count(file => IncidentRankingRules.DecidesPermission(file.Path, file.Text));
        deciders.ShouldBeGreaterThanOrEqualTo(
            MinimumPermissionDeciders,
            $"only {deciders} permission-deciding files were discovered; the discovery predicate lost the tree");
        var contract = files.Single(file => file.Path == IncidentRankingRules.ContractPath).Text;
        contract.ShouldContain("IRetrievalQuery");
        contract.ShouldContain("RetrievedIncident");

        // A permission-gated handler, the evaluator and an authorization helper that reach for retrieval are violations.
        var seeded = IncidentRankingRules.FindRetrievalInPermissionDecisions(
        [
            ("src/Modules/Evidgate.Modules.Healing/Application/HealingOptInApprove.cs",
                "[Permission(Permissions.HealingApprove)]\ninternal sealed class Approve { private IRetrievalQuery query; }"),
            ("src/Modules/Evidgate.Modules.Identity/Authorization/PermissionEvaluator.cs",
                "internal sealed class PermissionEvaluator : IPermissionEvaluator { private RetrievedIncident row; }"),
            ("src/Modules/Evidgate.Modules.Healing/Application/LabelHandler.cs",
                "[Permission(Permissions.IncidentLabel)]\ninternal sealed class Label { private readonly RetrievedIncident row; }"),
            ("src/Modules/Evidgate.Modules.Healing/Application/GetIncident.cs",
                "internal sealed class Get { private readonly IRetrievalQuery query; }"),
        ]);

        seeded.Count.ShouldBe(3);
        seeded.ShouldContain(violation => violation.Contains("HealingOptInApprove.cs", StringComparison.Ordinal));
        seeded.ShouldContain(violation => violation.Contains("PermissionEvaluator.cs", StringComparison.Ordinal));
        seeded.ShouldContain(violation => violation.Contains("LabelHandler.cs", StringComparison.Ordinal));
        seeded.ShouldNotContain(violation => violation.Contains("GetIncident.cs", StringComparison.Ordinal));
    }
}
