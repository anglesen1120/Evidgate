using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;

namespace Evidgate.Modules.Authoring.Trackers.Application;

// Acceptance-criterion matching: content first, then ordinal, so a reorder or removal never rewrites a neighbour.
internal sealed partial class TrackerImportPageWriter
{
    /// <summary>One criterion of the issue paired with the imported row it updates, or none when it is new.</summary>
    /// <param name="Text">The criterion text from the tracker.</param>
    /// <param name="Label">The reference label to write, or null when the key cannot carry one.</param>
    /// <param name="Found">The existing row to update, or null to create one.</param>
    private sealed record CriterionMatch(string Text, string? Label, ImportedRequirementRow? Found);

    private static class CriterionMatcher
    {
        /// <summary>
        /// Pairs the issue's criteria with the story's existing rows. A row keeps its own ordinal in its label (only
        /// the key prefix follows a rename); a new criterion takes the lowest ordinal no existing row carries.
        /// </summary>
        internal static List<CriterionMatch> Match(string key, IReadOnlyList<string> criteria, IReadOnlyList<ImportedRequirementRow> children)
        {
            var hashes = criteria.Select(RequirementRules.ContentHash).ToArray();
            var used = new bool[children.Count];
            var found = MatchByContent(criteria, children, hashes, used);
            PairLeftoversByOrdinal(found, children, used);

            var taken = children
                .Select(child => TrackerIssueShape.AcceptanceOrdinal(child.ExternalRef))
                .OfType<int>()
                .ToHashSet();
            var matches = new List<CriterionMatch>(criteria.Count);
            for (var index = 0; index < criteria.Count; index++)
            {
                var child = found[index];
                if (child is not null)
                {
                    var ordinal = TrackerIssueShape.AcceptanceOrdinal(child.ExternalRef);
                    matches.Add(new CriterionMatch(criteria[index], ordinal is { } number ? TrackerIssueShape.AcceptanceRef(key, number) : child.ExternalRef, child));
                    continue;
                }

                var free = 1;
                while (taken.Contains(free))
                {
                    free++;
                }

                taken.Add(free);
                matches.Add(new CriterionMatch(criteria[index], TrackerIssueShape.AcceptanceRef(key, free), null));
            }

            return matches;
        }

        // Same body text: an unchanged criterion keeps its row, preferring the row that already has the same ordinal.
        private static ImportedRequirementRow?[] MatchByContent(
            IReadOnlyList<string> criteria,
            IReadOnlyList<ImportedRequirementRow> children,
            string[] hashes,
            bool[] used)
        {
            var found = new ImportedRequirementRow?[criteria.Count];
            for (var index = 0; index < criteria.Count; index++)
            {
                var match = -1;
                for (var child = 0; child < children.Count; child++)
                {
                    if (used[child] || children[child].ContentHash != hashes[index])
                    {
                        continue;
                    }

                    if (match < 0)
                    {
                        match = child;
                    }

                    if (TrackerIssueShape.AcceptanceOrdinal(children[child].ExternalRef) == index + 1)
                    {
                        match = child;
                        break;
                    }
                }

                if (match >= 0)
                {
                    used[match] = true;
                    found[index] = children[match];
                }
            }

            return found;
        }

        // A leftover may be an edited text. Its label says where it was only while no matched row has moved. After a
        // reorder, insert or removal nothing tells an edit from a new criterion (removed rows stay), so a new row is
        // made: overwriting a neighbour would hand its history to another criterion.
        private static void PairLeftoversByOrdinal(ImportedRequirementRow?[] found, IReadOnlyList<ImportedRequirementRow> children, bool[] used)
        {
            for (var index = 0; index < found.Length; index++)
            {
                if (found[index] is { } matched && TrackerIssueShape.AcceptanceOrdinal(matched.ExternalRef) != index + 1)
                {
                    return;
                }
            }

            for (var index = 0; index < found.Length; index++)
            {
                for (var child = 0; found[index] is null && child < children.Count; child++)
                {
                    if (!used[child] && TrackerIssueShape.AcceptanceOrdinal(children[child].ExternalRef) == index + 1)
                    {
                        used[child] = true;
                        found[index] = children[child];
                    }
                }
            }
        }
    }
}
