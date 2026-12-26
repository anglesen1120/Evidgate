using System.Buffers;
using System.Globalization;
using System.Text;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Ingestion.Contracts;

namespace Evidgate.Modules.Healing.Domain;

/// <summary>
/// Replacement locators from the failed page's outline and the step's earlier test ids, at most one per strategy, best
/// first. A rule prefers no proposal to a wrong one: a doubt about which element is meant is a refusal.
/// </summary>
internal static class LocatorRules
{
    internal const string Version = "locator-rules-v1";

    /// <summary>
    /// Least character-trigram Jaccard similarity of the old and the new name. 0.6 keeps a small rename ("Save order",
    /// "Save the order": 0.667) and drops a neighbouring control ("Save order and pay": 0.5, "Place order": 0.42).
    /// </summary>
    private const double MinSimilarity = 0.6;

    private const int MaxTextLength = 200;
    private const decimal MaxProvenConfidence = 0.950m;
    private const decimal TestIdConfidence = 0.500m;

    /// <summary>Scales the similarity of a match in an outline that proves nothing below every proven one.</summary>
    private const decimal UnprovenWeight = 0.450m;

    // The reporter masks as "[REDACTED]", the server's catalogue as "[redacted:rule]" and its secret redactor as "***".
    private const string MaskedSpan = "[redacted";
    private const string MaskedSecret = "***";

    // The same fits the script generator accepts for a bare name.
    private static readonly string[] Pressable = ["button", "link", "menuitem", "tab"];
    private static readonly string[] Checkable = ["checkbox", "radio", "switch"];
    private static readonly string[] Uncheckable = ["checkbox", "switch"];
    private static readonly string[] Fillable = ["textbox", "searchbox", "spinbutton"];
    private static readonly string[] Selectable = ["combobox", "listbox"];

    private static readonly string[] FormControls = [.. Fillable, .. Selectable, .. Checkable, "slider"];

    // The only words a rename may add: determiners and "now". A noun could name another thing ("Copy invoice link").
    private static readonly HashSet<string> NeutralWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "this", "your", "my", "our", "now", "này", "ngay",
    };

    private static readonly Dictionary<string, string[]> RolesByAction = new(StringComparer.Ordinal)
    {
        ["click"] = Pressable,
        ["dblclick"] = Pressable,
        ["tap"] = Pressable,
        ["hover"] = Pressable,
        ["check"] = Checkable,
        ["setChecked"] = Checkable,
        ["uncheck"] = Uncheckable,
        ["fill"] = Fillable,
        ["type"] = Fillable,
        ["pressSequentially"] = Fillable,
        ["clear"] = Fillable,
        ["selectOption"] = Selectable,
    };

    internal static LocatorRuleResult Propose(LocatorRuleInput input)
    {
        var proposals = new List<LocatorProposal>(3);
        var refusal = FromOutline(input, proposals);

        // An earlier test id answers only where the outline could not speak: never past a page that refused the
        // drift. A failed test id is the exception, as the outline holds no test ids.
        var hostileTestId = (refusal is null or LocatorRefusal.OutlineUnavailable
                || (input.Old.Strategy == "testid" && refusal == LocatorRefusal.NoCloseNode))
            && FromHistory(input, proposals);
        if (proposals.Count > 0)
        {
            // A stable sort: equal confidence keeps the order role, label or text, test id.
            return new LocatorRuleResult([.. proposals.OrderByDescending(proposal => proposal.Confidence)], null);
        }

        return new LocatorRuleResult(
            [], hostileTestId && refusal == LocatorRefusal.NoCloseNode ? LocatorRefusal.HostileName : refusal);
    }

    /// <summary>Adds the outline's proposals; the result says why when it added none.</summary>
    private static LocatorRefusal? FromOutline(LocatorRuleInput input, List<LocatorProposal> proposals)
    {
        if (input.Outline is not { } outline)
        {
            return LocatorRefusal.OutlineUnavailable;
        }

        if (outline.Truncated)
        {
            return LocatorRefusal.OutlineTruncated;
        }

        var old = input.Old;
        if (IsPresent(old, outline.Nodes))
        {
            return LocatorRefusal.OldLocatorPresent;
        }

        var target = old.Strategy switch { "role" => old.Name, "label" or "text" => old.Value, _ => null };
        if (target is null)
        {
            return LocatorRefusal.NoCloseNode;
        }

        var picks = Search(input, target, outline.Nodes);
        foreach (var (strategy, pick) in picks)
        {
            if (pick.Node is { Name: { } name } node)
            {
                proposals.Add(Proposal(strategy, node.Role, name, pick.Score, outline.AtFailure));
            }
        }

        if (proposals.Count > 0)
        {
            return null;
        }

        return picks.Exists(found => found.Pick.Refusal == LocatorRefusal.AmbiguousNodes)
            ? LocatorRefusal.AmbiguousNodes
            : picks.Exists(found => found.Pick.Refusal == LocatorRefusal.HostileName)
                ? LocatorRefusal.HostileName
                : LocatorRefusal.NoCloseNode;
    }

    /// <summary>What each strategy that applies to the old locator finds in the outline.</summary>
    private static List<(string Strategy, Pick Pick)> Search(
        LocatorRuleInput input, string target, IReadOnlyList<OutlineNode> nodes)
    {
        var old = input.Old;
        var similarity = TrigramSimilarity.ForSubject(target, null);
        var fits = input.Action is { } action ? RolesByAction.GetValueOrDefault(action) : null;
        string[]? kept = old.Role is { } role ? [role] : null;
        var picks = new List<(string, Pick)>(2);
        if ((fits ?? kept) is { } roles)
        {
            picks.Add(("role", Best(nodes, target, similarity, roles, byRole: true)));
        }

        if (old.Strategy == "label")
        {
            // A click on a labelled box says nothing about which control it is; a fill or a choice does.
            var controls = fits is null || fits == Pressable ? FormControls : fits;
            picks.Add(("label", Best(nodes, target, similarity, controls, byRole: false)));
        }
        else if (old.Strategy == "text")
        {
            picks.Add(("text", Best(nodes, target, similarity, roles: null, byRole: false)));
        }

        return picks;
    }

    private static LocatorProposal Proposal(
        string strategy, string role, string name, double similarity, bool atFailure)
    {
        var locator = strategy == "role"
            ? new PatchLocator(strategy, role, name, null, Exact: true)
            : new PatchLocator(strategy, null, null, name, Exact: true);
        var score = Math.Round((decimal)similarity, 3);

        // The outline holds roles and accessible names, which is what a role locator matches. It drops page text and
        // does not say where a name comes from, so a count over it proves nothing for a text or a label locator.
        var proven = atFailure && strategy == "role";
        var confidence = proven ? Math.Min(score, MaxProvenConfidence) : Math.Round(score * UnprovenWeight, 3);
        return new LocatorProposal(locator, proven, confidence);
    }

    private static bool IsPresent(PatchLocator old, IReadOnlyList<OutlineNode> nodes) => old.Strategy switch
    {
        "role" => nodes.Any(node => node.Role == old.Role && node.Name == old.Name),
        "label" or "text" => nodes.Any(node => node.Name == old.Value),
        _ => false,
    };

    /// <summary>
    /// The one closest node of the given roles, any role for null. <paramref name="byRole"/> says what the locator
    /// selects by: role and name, or the name alone.
    /// </summary>
    private static Pick Best(
        IReadOnlyList<OutlineNode> nodes, string target, TrigramSimilarity similarity, string[]? roles, bool byRole)
    {
        OutlineNode? best = null;
        var bestScore = 0d;
        var tied = false;
        var hostile = false;
        foreach (var node in nodes)
        {
            if (node.Name is not { Length: > 0 } name || (roles is not null && !roles.Contains(node.Role)))
            {
                continue;
            }

            if (IsHostile(name))
            {
                hostile = true;
                continue;
            }

            var score = similarity.Score(name, null);
            if (score < MinSimilarity || !KeepsMeaning(target, name))
            {
                continue;
            }

            if (best is null || score > bestScore)
            {
                (best, bestScore, tied) = (node, score, false);
            }
            else if (score >= bestScore && !SameTarget(best, node, byRole))
            {
                tied = true;
            }
        }

        if (best is null)
        {
            return new Pick(null, 0d, hostile ? LocatorRefusal.HostileName : LocatorRefusal.NoCloseNode);
        }

        // The uniqueness test: the new locator must select exactly one element of the outline.
        return tied || nodes.Count(node => SameTarget(best, node, byRole)) != 1
            ? new Pick(null, 0d, LocatorRefusal.AmbiguousNodes)
            : new Pick(best, bestScore, default);
    }

    private static bool SameTarget(OutlineNode left, OutlineNode right, bool byRole) =>
        left.Name == right.Name && (!byRole || left.Role == right.Role);

    // Trigrams alone rate "Unsave order" or "Don't save order" close to "Save order": each old word must still be a
    // word of the new name, at most one word may be new and only a neutral one, and no digit or currency sign added.
    private static bool KeepsMeaning(string old, string name)
    {
        var before = old.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var after = name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return after.Length <= before.Length + 1
            && before.All(word => after.Any(next => IsFormOf(next, word)))
            && after.All(next => NeutralWords.Contains(next) || before.Any(word => IsFormOf(next, word)))
            && !name.Any(c => IsAmount(c) && name.AsSpan().Count(c) > old.AsSpan().Count(c));
    }

    // The same word, a short ending ("order", "orders") or an end mark. "a" is not "all", "address-and-pay" is new.
    private static bool IsFormOf(string next, string word)
    {
        if (next.Equals(word, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var core = next.AsSpan().TrimEnd(".:*…!?");
        if (!core.StartsWith(word, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var ending = core[word.Length..];
        if (ending.IsEmpty)
        {
            return true;
        }

        if (word.Length < 3 || ending.Length > 3)
        {
            return false;
        }

        foreach (var letter in ending)
        {
            if (!char.IsLetter(letter))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAmount(char c) =>
        char.IsDigit(c) || char.GetUnicodeCategory(c) == UnicodeCategory.CurrencySymbol;

    /// <summary>Adds the step's one earlier test id; true when that id may not be written into a script.</summary>
    private static bool FromHistory(LocatorRuleInput input, List<LocatorProposal> proposals)
    {
        var current = input.Old.Strategy == "testid" ? input.Old.Value : null;
        string? earlier = null;
        foreach (var id in input.EarlierTestIds)
        {
            if (id == current || id == earlier)
            {
                continue;
            }

            if (earlier is not null)
            {
                return false;
            }

            earlier = id;
        }

        if (earlier is null)
        {
            return false;
        }

        if (IsHostile(earlier))
        {
            return true;
        }

        var locator = new PatchLocator("testid", null, null, earlier, Exact: false);
        proposals.Add(new LocatorProposal(locator, UniquenessProven: false, TestIdConfidence));
        return false;
    }

    /// <summary>Text that could break out of a script literal, mislead a reviewer or is not the real name.</summary>
    private static bool IsHostile(string text)
    {
        if (text.Length is 0 or > MaxTextLength
            || text.Contains(MaskedSpan, StringComparison.OrdinalIgnoreCase)
            || text.Contains(MaskedSecret, StringComparison.Ordinal))
        {
            return true;
        }

        var rest = text.AsSpan();
        while (!rest.IsEmpty)
        {
            // Anything but Done is an unpaired surrogate.
            if (Rune.DecodeFromUtf16(rest, out var rune, out var used) != OperationStatus.Done
                || FailedLocator.IsForbiddenChar(rest[0])
                || InvisibleCharacters.Classify(rune.Value) != InvisibleKind.None
                || rest[0] is '"' or '\\' or '`')
            {
                return true;
            }

            rest = rest[used..];
        }

        return false;
    }

    /// <summary>A strategy's one node with its similarity, or why there is none.</summary>
    private readonly record struct Pick(OutlineNode? Node, double Score, LocatorRefusal Refusal);
}
