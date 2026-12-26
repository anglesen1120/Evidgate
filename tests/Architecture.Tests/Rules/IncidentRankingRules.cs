using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Architecture.Tests.Rules;

/// <summary>
/// Similarity and the rank class order prior incidents for a reader; they never authorize, approve, label or apply
/// anything (00 §5.5 / FR-08-5). The ranking members may be named only by the contract, the ranker and the retrieval
/// query, and the retrieval surface only by those, its store and the module registration. A permission, approval,
/// label or apply path that starts reading either turns this rule red; a real reader is added here on purpose.
/// </summary>
public static class IncidentRankingRules
{
    private const string Healing = "src/Modules/Evidgate.Modules.Healing";

    /// <summary>The retrieval contract that declares the ranking members.</summary>
    public const string ContractPath =
        "src/Modules/Evidgate.Modules.Healing.Contracts/IncidentRetrieval.cs";

    /// <summary>The ranker, the one place that computes and orders a rank class.</summary>
    public const string RankerPath = Healing + "/Domain/IncidentRanker.cs";

    /// <summary>The retrieval query that maps a ranked row to its contract record.</summary>
    public const string QueryPath = Healing + "/Application/IncidentRetrieval.cs";

    /// <summary>The members that rank results and carry no decision.</summary>
    public static readonly string[] RankingNames = ["Similarity", "RankClass", "IncidentRankClass"];

    /// <summary>The ways to obtain ranked results, whose order and explanation codes carry the rank too.</summary>
    public static readonly string[] RetrievalNames =
    [
        "IRetrievalQuery", "RetrievedIncident", "RetrievalExplanation", "IncidentRanker", "IIncidentRetrievalStore",
        "IncidentRetrievalQuery", "IncidentRetrievalStore",
    ];

    /// <summary>The only production files allowed to name a ranking member.</summary>
    public static readonly string[] RankingAllowList = [ContractPath, RankerPath, QueryPath];

    /// <summary>The only production files allowed to name the retrieval surface.</summary>
    public static readonly string[] RetrievalAllowList =
    [
        ContractPath, RankerPath, QueryPath,
        Healing + "/Infrastructure/Persistence/IncidentRetrievalStore.cs",
        Healing + "/HealingModule.cs",
        // Keeps the returned incident ids beside a candidate as references; no gate or choice reads them.
        Healing + "/Application/CandidatePreparation.cs",
    ];

    /// <summary>Ranking references in code outside the allow-list, one violation each.</summary>
    public static List<string> FindRankingReferences(IEnumerable<(string Path, string Text)> files) =>
        Find(files, RankingNames, RankingAllowList, "ranking signals order results and grant nothing");

    /// <summary>Retrieval-surface references outside the allow-list, one violation each.</summary>
    public static List<string> FindRetrievalReferences(IEnumerable<(string Path, string Text)> files) =>
        Find(files, RetrievalNames, RetrievalAllowList, "similarity grants nothing, so a new reader is added on purpose");

    // Comments are trivia and never count; a conditional directive or disabled text is refused so a hidden branch
    // cannot carry the reference.
    private static List<string> Find(
        IEnumerable<(string Path, string Text)> files, string[] names, string[] allowed, string reason)
    {
        var violations = new List<string>();
        foreach (var (path, text) in files)
        {
            if (allowed.Contains(path, StringComparer.Ordinal))
            {
                continue;
            }

            var root = CSharpSyntaxTree.ParseText(text).GetRoot();
            var conditional = ConditionalSourceText.FirstLine(root);
            if (conditional != 0)
            {
                violations.Add($"{path}:{conditional} conditional text hides code from this scan");
                continue;
            }

            violations.AddRange(Names(root, names)
                .Select(token => $"{path}:{Line(token)} names {token.ValueText}: {reason}"));
        }

        return violations;
    }

    /// <summary>Identifier and string-literal tokens equal to one of <paramref name="names"/>; comments are not tokens.</summary>
    private static IEnumerable<SyntaxToken> Names(SyntaxNode root, string[] names) =>
        root.DescendantTokens().Where(token =>
            (token.IsKind(SyntaxKind.IdentifierToken) || token.IsKind(SyntaxKind.StringLiteralToken))
            && names.Contains(token.ValueText, StringComparer.Ordinal));

    private static int Line(SyntaxToken token) => token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
