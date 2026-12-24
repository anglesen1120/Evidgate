using Evidgate.Modules.Authoring.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The pure testability formula: hand-calculated means, exact rationals and round-half-up.</summary>
public sealed class TestabilityFormulaUnitTests
{
    [Fact]
    public void Measure_AllBoundScripts_Scores100()
    {
        var measurement = TestabilityFormula.Measure([new TestabilityGroup(3, 0, 1, 2)]);

        measurement.Score.ShouldBe(100);
        measurement.UnavailableReason.ShouldBeNull();
        measurement.Evidence.ShouldBe(new TestabilityEvidenceCounts(6, 2, 0, 2, 0));
    }

    [Fact]
    public void Measure_MixedGroupedCases_ScoresTheUnweightedMean()
    {
        // 3/4 once and 1/2 twice: (0.75 + 0.5 + 0.5) / 3 = 7/12 = 58.333%, rounded to 58.
        var measurement = TestabilityFormula.Measure(
        [
            new TestabilityGroup(3, 1, 0, 1),
            new TestabilityGroup(1, 1, 0, 2),
        ]);

        measurement.Score.ShouldBe(58);
        measurement.Evidence.ShouldBe(new TestabilityEvidenceCounts(5, 0, 3, 3, 0));
    }

    [Fact]
    public void Measure_NotApplicableOnlyCase_IsExcludedFromTheMeanAndCounted()
    {
        var mixed = TestabilityFormula.Measure(
        [
            new TestabilityGroup(0, 0, 3, 2),
            new TestabilityGroup(1, 1, 0, 1),
        ]);
        mixed.Score.ShouldBe(50);
        mixed.Evidence.ShouldBe(new TestabilityEvidenceCounts(1, 6, 1, 1, 2));

        var only = TestabilityFormula.Measure([new TestabilityGroup(0, 0, 2, 1)]);
        only.Score.ShouldBeNull();
        only.UnavailableReason.ShouldBe(TestabilityFormula.NoEvidence);
        only.Evidence.ShouldBe(new TestabilityEvidenceCounts(0, 2, 0, 0, 1));
    }

    [Fact]
    public void Measure_NoGroups_IsNoEvidenceNotNullZero()
    {
        var measurement = TestabilityFormula.Measure([]);

        measurement.Score.ShouldBeNull();
        measurement.UnavailableReason.ShouldBe(TestabilityFormula.NoEvidence);
        measurement.Evidence.ShouldBe(new TestabilityEvidenceCounts(0, 0, 0, 0, 0));
    }

    [Fact]
    public void Measure_NonTerminatingRatios_RoundHalfUp()
    {
        // 2/3 = 66.666% rounds up to 67; a truncating percentage would answer 66.
        TestabilityFormula.Measure([new TestabilityGroup(2, 1, 0, 1)]).Score.ShouldBe(67);
        TestabilityFormula.Measure([new TestabilityGroup(1, 2, 0, 1)]).Score.ShouldBe(33);

        // 1/7, 2/7 and 3/7 average 2/7 = 28.571%, rounded to 29.
        var thirds = TestabilityFormula.Measure(
        [
            new TestabilityGroup(1, 6, 0, 1),
            new TestabilityGroup(2, 5, 0, 1),
            new TestabilityGroup(3, 4, 0, 1),
        ]);
        thirds.Score.ShouldBe(29);

        // (2/3 + 1/8) / 2 = 19/48 = 39.5833%, rounded to 40; per-case two-decimal truncation gives 39.
        var combined = TestabilityFormula.Measure(
        [
            new TestabilityGroup(2, 1, 0, 1),
            new TestabilityGroup(1, 7, 0, 1),
        ]);
        combined.Score.ShouldBe(40);
    }

    [Fact]
    public void Measure_ExactHalfPercent_RoundsUp()
    {
        // 1/8 = 12.5% -> 13 (round-half-even would answer 12).
        TestabilityFormula.Measure([new TestabilityGroup(1, 7, 0, 1)]).Score.ShouldBe(13);

        // 1/200 = 0.5% -> 1 (round-half-even and truncation would answer 0).
        TestabilityFormula.Measure([new TestabilityGroup(1, 199, 0, 1)]).Score.ShouldBe(1);

        // 199/200 = 99.5% -> 100.
        TestabilityFormula.Measure([new TestabilityGroup(199, 1, 0, 1)]).Score.ShouldBe(100);

        // 1/201 = 0.4975% -> 0: just below the half stays down.
        TestabilityFormula.Measure([new TestabilityGroup(1, 200, 0, 1)]).Score.ShouldBe(0);
    }

    [Fact]
    public void Measure_LargeCaseCount_SumsInLongAndBigInteger()
    {
        var measurement = TestabilityFormula.Measure([new TestabilityGroup(200, 0, 0, 1_000_000)]);

        measurement.Score.ShouldBe(100);
        measurement.Evidence.Bound.ShouldBe(200_000_000);
        measurement.Evidence.Cases.ShouldBe(1_000_000);
    }
}
