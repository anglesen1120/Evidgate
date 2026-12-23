using System.Text.RegularExpressions;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The role-prompt research memo keeps its required sections, and every source it names carries a licence, a licence
/// link pinned to a commit and a copy disposition that stays "no" while the licence is unclear.
/// </summary>
public sealed partial class RolePromptResearchReviewTests
{
    private const string MemoPath = "docs/research/role-prompts-github-review.md";
    private const string ShortlistLink = "Licence link at commit";
    private const string LedgerLink = "Licence permalink at commit";

    private static readonly string[] Sections =
    [
        "## 1. Header, scope and method",
        "## 2. Shortlist",
        "### Rejected after inspection",
        "## 3. Gap matrix",
        "## 4. Licence table",
        "## 5. Ideas not copied",
        "## 6. Recommendation",
        "## 7. Unresolved evidence",
    ];

    [Fact]
    public void MemoAndLicenceLedgerComplete()
    {
        var memo = File.ReadAllText(Path.Combine(RepositoryPaths.RepoRoot, MemoPath));

        Defects(memo).ShouldBeEmpty();

        var unlicensed = PinnedLink().Replace(memo, string.Empty, 1);
        Defects(unlicensed).ShouldContain(
            defect => defect.EndsWith("has no licence or licence link", StringComparison.Ordinal));

        var copied = memo.Replace("| n |", "| y |", StringComparison.Ordinal);
        Defects(copied).ShouldContain(
            defect => defect.EndsWith("copies from an unclear licence", StringComparison.Ordinal));

        var unpinned = memo.Replace("| ⚠️ none — no licence file in inspected tree |", "| — |", StringComparison.Ordinal);
        Defects(unpinned).ShouldContain(
            defect => defect.EndsWith("has a licence row without a licence link", StringComparison.Ordinal));
    }

    private static List<string> Defects(string memo)
    {
        var defects = Sections
            .Where(section => !memo.Contains('\n' + section + '\n', StringComparison.Ordinal))
            .Select(section => "missing section " + section)
            .ToList();
        var rows = Rows(memo);
        var ledger = rows
            .Where(row => row.ContainsKey(LedgerLink))
            .SelectMany(row => row["ID"].Split(", ").Select(id => (id, row)))
            .ToDictionary(pair => pair.id, pair => pair.row, StringComparer.Ordinal);
        var sources = rows.Where(row => row.ContainsKey(ShortlistLink)).ToList();

        if (sources.Count == 0 || ledger.Count == 0)
        {
            defects.Add("no source rows or no licence rows");
        }

        foreach (var source in sources)
        {
            var spdx = source["Licence SPDX"];
            var link = source[ShortlistLink];
            var copy = source["copy"];
            var unclear = link.StartsWith('⚠') || spdx.StartsWith("none", StringComparison.Ordinal);

            foreach (var id in source["ID"].Split(", "))
            {
                if (!ledger.TryGetValue(id, out var licence))
                {
                    defects.Add(id + " has no licence row");
                    continue;
                }

                if (!licence[LedgerLink].StartsWith("⚠️ none", StringComparison.Ordinal)
                    && !PinnedLink().IsMatch(licence[LedgerLink]))
                {
                    defects.Add(id + " has a licence row without a licence link");
                }

                var allowed = licence["Copy disposition"].StartsWith("**Text allowed", StringComparison.Ordinal);
                if (copy.StartsWith('y') != allowed)
                {
                    defects.Add(id + " copy disposition differs between the tables");
                }
            }

            if (spdx.Length == 0 || (!link.StartsWith("⚠️ none", StringComparison.Ordinal) && !PinnedLink().IsMatch(link)))
            {
                defects.Add(source["ID"] + " has no licence or licence link");
            }

            if (!copy.StartsWith('y') && !copy.StartsWith('n'))
            {
                defects.Add(source["ID"] + " states no copy answer");
            }

            if (unclear && !copy.StartsWith('n'))
            {
                defects.Add(source["ID"] + " copies from an unclear licence");
            }
        }

        return defects;
    }

    /// <summary>Every table row of the memo, keyed by its table's header cells.</summary>
    private static List<Dictionary<string, string>> Rows(string memo)
    {
        var rows = new List<Dictionary<string, string>>();
        string[]? header = null;

        foreach (var line in memo.Split('\n'))
        {
            if (!line.StartsWith('|'))
            {
                header = null;
                continue;
            }

            var cells = line.Trim().Trim('|').Split(" | ").Select(cell => cell.Trim()).ToArray();

            if (header is null)
            {
                header = cells;
            }
            else if (!line.StartsWith("|---", StringComparison.Ordinal))
            {
                // A short row loses its last columns, so reading one of them fails the test.
                rows.Add(header.Zip(cells).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal));
            }
        }

        return rows;
    }

    [GeneratedRegex(
        @"\[[^\]]+\]\(https://github\.com/[^)\s]+/blob/[0-9a-f]{40}/[^)\s]+\)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex PinnedLink();
}
