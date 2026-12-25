using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Healing.Domain;

/// <summary>The stored columns of one incident the ranker compares: the subject or a candidate. Never leaves the module.</summary>
/// <param name="Id">The incident id.</param>
/// <param name="RunId">The run it belongs to.</param>
/// <param name="CaseId">The failing test case.</param>
/// <param name="Fingerprint">The fingerprint, or null when nothing identified the break.</param>
/// <param name="FingerprintVersion">The fingerprint rules version, or null.</param>
/// <param name="ErrorClass">The failure class.</param>
/// <param name="LocatorStrategy">How the failed locator was written, or null.</param>
/// <param name="OldLocator">The masked locator value, or null. Never log it.</param>
/// <param name="OldLocatorName">The masked accessible name, or null. Never log it.</param>
/// <param name="LocatorAction">The action on the locator, or null.</param>
/// <param name="Engine">The framework that ran the case.</param>
/// <param name="Label">The current label, or null before triage.</param>
/// <param name="LabelSource"><c>rule</c>, <c>model</c> or <c>human</c> beside a label.</param>
/// <param name="CreatedAt">When the incident was recorded.</param>
/// <param name="ErrorText">The masked error text, or null; read for similarity only and never returned.</param>
internal sealed record IncidentFacts(
    Guid Id,
    Guid RunId,
    Guid CaseId,
    string? Fingerprint,
    string? FingerprintVersion,
    string ErrorClass,
    string? LocatorStrategy,
    string? OldLocator,
    string? OldLocatorName,
    string? LocatorAction,
    string Engine,
    string? Label,
    string? LabelSource,
    DateTimeOffset CreatedAt,
    string? ErrorText);

/// <summary>A candidate with its class, similarity and the signals that hold for it.</summary>
/// <param name="Facts">The candidate's facts.</param>
/// <param name="RankClass">How it matched the subject.</param>
/// <param name="Similarity">Trigram similarity of locator and error text, 0 to 1.</param>
/// <param name="Explanation">The codes from <see cref="RetrievalExplanation"/> that hold; never empty.</param>
internal sealed record RankedIncident(
    IncidentFacts Facts, IncidentRankClass RankClass, double Similarity, IReadOnlyList<string> Explanation);

/// <summary>
/// v0 ranker over the two bounded candidate sets. Pure and deterministic: the result never depends on input order, and
/// similarity only orders results inside a class. The subject is never its own candidate and a row found by both sets
/// is ranked once.
/// </summary>
internal static class IncidentRanker
{
    /// <summary>Ranks <paramref name="candidates"/> against <paramref name="subject"/> and returns at most <paramref name="k"/>.</summary>
    public static IReadOnlyList<RankedIncident> Rank(
        IncidentFacts subject, IEnumerable<IncidentFacts> candidates, int k)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(candidates);
        if (k <= 0)
        {
            return [];
        }

        var similarity = TrigramSimilarity.ForSubject(subject.OldLocator, subject.ErrorText);
        var seen = new HashSet<Guid> { subject.Id };
        var ranked = new List<RankedIncident>();
        foreach (var candidate in candidates)
        {
            if (!seen.Add(candidate.Id) || Classify(subject, candidate) is not { } found)
            {
                continue;
            }

            ranked.Add(new RankedIncident(
                candidate, found.Class, similarity.Score(candidate.OldLocator, candidate.ErrorText), found.Explanation));
        }

        ranked.Sort((left, right) => Compare(left, right, subject));
        return ranked.Count <= k ? ranked : ranked.GetRange(0, k);
    }

    private static Classification? Classify(IncidentFacts subject, IncidentFacts candidate)
    {
        var sameFingerprint = subject.Fingerprint is not null
            && string.Equals(subject.Fingerprint, candidate.Fingerprint, StringComparison.Ordinal)
            && string.Equals(subject.FingerprintVersion, candidate.FingerprintVersion, StringComparison.Ordinal);
        var sameErrorClass = string.Equals(subject.ErrorClass, candidate.ErrorClass, StringComparison.Ordinal);
        if (!sameFingerprint && !sameErrorClass)
        {
            return null;
        }

        var sameLocator = string.Equals(subject.OldLocator, candidate.OldLocator, StringComparison.Ordinal);
        var sameName = string.Equals(subject.OldLocatorName, candidate.OldLocatorName, StringComparison.Ordinal);
        var explanation = new List<string>(7);
        if (sameFingerprint)
        {
            explanation.Add(RetrievalExplanation.SameFingerprint);
        }

        if (sameErrorClass)
        {
            explanation.Add(RetrievalExplanation.SameErrorClass);
        }

        // A differing locator or name is a signal only inside a fingerprint match; equal nulls are class-equal but no signal.
        if (sameFingerprint && !sameLocator)
        {
            explanation.Add(RetrievalExplanation.LocatorDiffers);
        }

        if (sameFingerprint && !sameName)
        {
            explanation.Add(RetrievalExplanation.NameDiffers);
        }

        if (sameLocator && subject.OldLocator is not null)
        {
            explanation.Add(RetrievalExplanation.SameLocator);
        }

        if (sameName && subject.OldLocatorName is not null)
        {
            explanation.Add(RetrievalExplanation.SameLocatorName);
        }

        if (string.Equals(subject.Engine, candidate.Engine, StringComparison.Ordinal))
        {
            explanation.Add(RetrievalExplanation.SameEngine);
        }

        var rankClass = !sameFingerprint
            ? IncidentRankClass.SameErrorClass
            : !sameName ? IncidentRankClass.NameDiffers
            : sameLocator ? IncidentRankClass.SameLocator
            : IncidentRankClass.LocatorDiffers;
        return new Classification(rankClass, explanation);
    }

    // Class first, then similarity, same engine as the subject, newest, and finally id, so equal rows never swap.
    private static int Compare(RankedIncident left, RankedIncident right, IncidentFacts subject)
    {
        var byClass = left.RankClass.CompareTo(right.RankClass);
        if (byClass != 0)
        {
            return byClass;
        }

        var bySimilarity = right.Similarity.CompareTo(left.Similarity);
        if (bySimilarity != 0)
        {
            return bySimilarity;
        }

        var leftSameEngine = string.Equals(left.Facts.Engine, subject.Engine, StringComparison.Ordinal);
        var rightSameEngine = string.Equals(right.Facts.Engine, subject.Engine, StringComparison.Ordinal);
        var byEngine = rightSameEngine.CompareTo(leftSameEngine);
        if (byEngine != 0)
        {
            return byEngine;
        }

        var byCreated = right.Facts.CreatedAt.CompareTo(left.Facts.CreatedAt);
        if (byCreated != 0)
        {
            return byCreated;
        }

        return left.Facts.Id.CompareTo(right.Facts.Id);
    }

    private readonly record struct Classification(IncidentRankClass Class, List<string> Explanation);
}
