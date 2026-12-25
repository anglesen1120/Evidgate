using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Architecture.Tests.Rules;

/// <summary>
/// Similarity and the rank class order prior incidents for a reader; they never authorize, approve, label or apply
/// anything (00 §5.5 / FR-08-5). The ranking members of the retrieval contract may be named only by the contract, the
/// ranker and the retrieval query, so a permission, approval, label or apply path that starts reading them turns this
/// rule red, and a permission-deciding file may not name the retrieval surface at all.
/// </summary>
public static class IncidentRankingRules
{
    /// <summary>The retrieval contract that declares the ranking members.</summary>
    public const string ContractPath =
        "src/Modules/Evidgate.Modules.Healing.Contracts/IncidentRetrieval.cs";

    /// <summary>The ranker, the one place that computes and orders a rank class.</summary>
    public const string RankerPath = "src/Modules/Evidgate.Modules.Healing/Domain/IncidentRanker.cs";

    /// <summary>The retrieval query that maps a ranked row to its contract record.</summary>
    public const string QueryPath = "src/Modules/Evidgate.Modules.Healing/Application/IncidentRetrieval.cs";

    /// <summary>The members that rank results and carry no decision.</summary>
    public static readonly string[] RankingNames = ["Similarity", "RankClass", "IncidentRankClass"];

    /// <summary>The retrieval surface a permission decision must not reach for.</summary>
    public static readonly string[] RetrievalNames = ["IRetrievalQuery", "RetrievedIncident"];

    /// <summary>The only production files allowed to name a ranking member: the contract, the ranker, the query.</summary>
    public static readonly string[] RankingAllowList = [ContractPath, RankerPath, QueryPath];

    private static readonly string[] PermissionTokens = ["IPermissionEvaluator", "PermissionAttribute"];

    /// <summary>
    /// Ranking references in code outside the allow-list, one violation each. Comments are trivia and never count, and
    /// a conditional directive or disabled text is refused so a hidden branch cannot carry the reference.
    /// </summary>
    public static List<string> FindRankingReferences(IEnumerable<(string Path, string Text)> files)
    {
        var violations = new List<string>();
        foreach (var (path, text) in files)
        {
            if (RankingAllowList.Contains(path, StringComparer.Ordinal))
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

            violations.AddRange(Names(root, RankingNames)
                .Select(token =>
                    $"{path}:{Line(token)} names {token.ValueText}: ranking signals order results and grant nothing"));
        }

        return violations;
    }

    /// <summary>
    /// Retrieval-surface references in files that decide permissions, one violation each. The scan answers a
    /// violation when it finds no permission-deciding file at all, so a renamed layout cannot pass vacuously.
    /// </summary>
    public static List<string> FindRetrievalInPermissionDecisions(IEnumerable<(string Path, string Text)> files)
    {
        var violations = new List<string>();
        var decisions = 0;
        foreach (var (path, text) in files)
        {
            var root = CSharpSyntaxTree.ParseText(text).GetRoot();
            if (!DecidesPermission(path, root))
            {
                continue;
            }

            decisions++;
            violations.AddRange(Names(root, RetrievalNames)
                .Select(token => $"{path}:{Line(token)} names {token.ValueText} in a permission decision: similarity grants nothing"));
        }

        if (decisions == 0)
        {
            violations.Add("no permission-deciding file was found; the scan is blind");
        }

        return violations;
    }

    /// <summary>True when the file decides a permission: it lives in an authorization folder, gates with the attribute, or implements the evaluator.</summary>
    public static bool DecidesPermission(string path, string text) =>
        DecidesPermission(path, CSharpSyntaxTree.ParseText(text).GetRoot());

    /// <summary>True when the parsed file decides a permission: it lives in an authorization folder, gates with the attribute, or implements the evaluator.</summary>
    public static bool DecidesPermission(string path, SyntaxNode root)
    {
        if (path.Contains("/Authorization/", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var attribute in root.DescendantNodes().OfType<AttributeSyntax>())
        {
            var name = attribute.Name.ToString();
            if (name is "Permission" or "PermissionAttribute" || name.EndsWith(".Permission", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return root.DescendantTokens().Any(token => token.IsKind(SyntaxKind.IdentifierToken)
            && PermissionTokens.Contains(token.ValueText, StringComparer.Ordinal));
    }

    /// <summary>Identifier and string-literal tokens equal to one of <paramref name="names"/>; comments are not tokens.</summary>
    private static IEnumerable<SyntaxToken> Names(SyntaxNode root, string[] names) =>
        root.DescendantTokens().Where(token =>
            (token.IsKind(SyntaxKind.IdentifierToken) || token.IsKind(SyntaxKind.StringLiteralToken))
            && names.Contains(token.ValueText, StringComparer.Ordinal));

    private static int Line(SyntaxToken token) => token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
