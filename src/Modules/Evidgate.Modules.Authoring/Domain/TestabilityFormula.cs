using System.Numerics;

namespace Evidgate.Modules.Authoring.Domain;

/// <summary>One group of cases whose newest scripts share the same step counts.</summary>
/// <param name="BoundCount">Bound steps of that newest script.</param>
/// <param name="UnboundCount">Unbound steps of that newest script.</param>
/// <param name="NotApplicableCount">Not-applicable steps of that newest script.</param>
/// <param name="CaseCount">How many approved cases have that newest script.</param>
internal sealed record TestabilityGroup(int BoundCount, int UnboundCount, int NotApplicableCount, long CaseCount);

/// <summary>The evidence a measurement summed over the newest scripts of a project's approved cases.</summary>
/// <param name="Bound">Sum of bound steps.</param>
/// <param name="NotApplicable">Sum of not-applicable steps.</param>
/// <param name="Unbound">Sum of unbound steps.</param>
/// <param name="Cases">Cases inside the mean (at least one element step).</param>
/// <param name="CasesWithoutElementSteps">Cases whose newest script has neither a bound nor an unbound step.</param>
internal sealed record TestabilityEvidenceCounts(
    long Bound,
    long NotApplicable,
    long Unbound,
    long Cases,
    long CasesWithoutElementSteps);

/// <summary>The result of one measurement: a score, or the reason there is none, always with its evidence.</summary>
/// <param name="Score">0..100, or null when no case had an element step.</param>
/// <param name="Evidence">The summed evidence.</param>
/// <param name="UnavailableReason"><c>no_evidence</c> when <paramref name="Score"/> is null.</param>
internal sealed record TestabilityMeasurement(int? Score, TestabilityEvidenceCounts Evidence, string? UnavailableReason);

/// <summary>
/// The testability score: the unweighted mean over a project's approved cases of the fraction of element steps its
/// newest script bound, in exact integer arithmetic and rounded half up, so a third never becomes 33.33 and a
/// half never rounds down.
/// </summary>
internal static class TestabilityFormula
{
    /// <summary>The version of this formula; stored beside every measurement.</summary>
    internal const int FormulaVersion = 1;

    /// <summary>The reason a measurement has no score: no approved case has a script with an element step.</summary>
    internal const string NoEvidence = "no_evidence";

    /// <summary>Computes the score and the evidence counts from the grouped newest scripts.</summary>
    /// <param name="groups">One entry per distinct step-count triple, with how many cases share it.</param>
    internal static TestabilityMeasurement Measure(IReadOnlyList<TestabilityGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);

        long bound = 0;
        long unbound = 0;
        long notApplicable = 0;
        long cases = 0;
        long withoutElementSteps = 0;

        // The exact sum of per-case ratios as numerator/denominator; reduced after every group so the numbers stay small.
        var numerator = BigInteger.Zero;
        var denominator = BigInteger.One;

        foreach (var group in groups)
        {
            var elementSteps = group.BoundCount + group.UnboundCount;
            bound = checked(bound + (group.BoundCount * group.CaseCount));
            unbound = checked(unbound + (group.UnboundCount * group.CaseCount));
            notApplicable = checked(notApplicable + (group.NotApplicableCount * group.CaseCount));
            if (elementSteps == 0)
            {
                withoutElementSteps = checked(withoutElementSteps + group.CaseCount);
                continue;
            }

            cases = checked(cases + group.CaseCount);
            numerator = (numerator * elementSteps) + (BigInteger.Multiply(group.BoundCount, group.CaseCount) * denominator);
            denominator *= elementSteps;
            var divisor = BigInteger.GreatestCommonDivisor(numerator, denominator);
            if (!divisor.IsOne)
            {
                numerator /= divisor;
                denominator /= divisor;
            }
        }

        var evidence = new TestabilityEvidenceCounts(bound, notApplicable, unbound, cases, withoutElementSteps);
        if (cases == 0)
        {
            return new TestabilityMeasurement(null, evidence, NoEvidence);
        }

        // 100 * numerator / (denominator * cases), rounded half up: floor((200 * numerator + denominator * cases) /
        // (2 * denominator * cases)). Both terms are positive, so the quotient is the half-up result.
        var scaled = 200 * numerator;
        var whole = denominator * cases;
        var score = (int)((scaled + whole) / (2 * whole));
        return new TestabilityMeasurement(score, evidence, null);
    }
}
