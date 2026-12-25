using Evidgate.Modules.Healing.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Character-trigram Jaccard over locator and error text: normalisation, field mean, bounds and short input.</summary>
public sealed class TrigramSimilarityTests
{
    [Fact]
    public void Score_IdenticalText_IsOne()
    {
        var similarity = TrigramSimilarity.ForSubject("#save-button", "Timeout waiting for the save button");

        similarity.Score("#save-button", "Timeout waiting for the save button").ShouldBe(1d);
    }

    [Fact]
    public void Score_CaseAndWhitespaceDiffer_DiffersNothing()
    {
        var similarity = TrigramSimilarity.ForSubject("#Save-Button", "Timeout   waiting\nfor the save button");

        similarity.Score("#save-button", "timeout waiting for the save button").ShouldBe(1d);
    }

    [Fact]
    public void Score_DisjointText_IsZero()
    {
        var similarity = TrigramSimilarity.ForSubject("abcdef", "ghijkl");

        similarity.Score("abcdef", "ghijkl").ShouldBe(1d);
        similarity.Score("mnopqr", "stuvwx").ShouldBe(0d);
    }

    [Fact]
    public void Score_CandidateLackingAField_ScoresZeroForThatField()
    {
        var similarity = TrigramSimilarity.ForSubject("#save-button", "Timeout waiting for the save button");

        // Mean of the field the candidate has and the absent one it scores 0 on.
        similarity.Score("#save-button", null).ShouldBe(0.5d, 0.0001);
        similarity.Score(null, "Timeout waiting for the save button").ShouldBe(0.5d, 0.0001);
        similarity.Score(null, null).ShouldBe(0d);
    }

    [Fact]
    public void Score_SubjectWithNoFields_IsZero()
    {
        var similarity = TrigramSimilarity.ForSubject(null, "   ");

        similarity.Score("#save-button", "Timeout waiting").ShouldBe(0d);
    }

    [Fact]
    public void Score_ShortText_StillCompares()
    {
        var similarity = TrigramSimilarity.ForSubject("ab", null);

        similarity.Score("ab", null).ShouldBe(1d);
        similarity.Score("cd", null).ShouldBe(0d);
        similarity.Score("a", null).ShouldBe(0d);
    }

    [Fact]
    public void Score_StaysWithinZeroAndOne()
    {
        var subject = TrigramSimilarity.ForSubject("role=button[name=Save]", "Error: expect(locator).toBeVisible() failed");
        (string? Locator, string? Error)[] candidates =
        [
            ("", ""), ("role", "Error"), ("role=button[name=Save]", "Error: boom"),
            ("x", "Error: expect(locator).toBeVisible() failed"), ("role=button[name=Cancel]", "Timeout"),
            ("role=button[name=Save]", null), (null, "Error: expect(locator).toBeVisible() failed"),
        ];

        foreach (var (locator, error) in candidates)
        {
            var score = subject.Score(locator, error);
            score.ShouldBeInRange(0d, 1d, $"{locator}|{error}");
        }
    }

    [Fact]
    public void Score_OverlongErrorText_IsMeasuredWithinItsFullLength()
    {
        var text = string.Concat(Enumerable.Repeat("Error: locator.click timeout waiting for selector ", 200));
        var similarity = TrigramSimilarity.ForSubject("#save", text);

        similarity.Score("#save", text).ShouldBe(1d);
        similarity.Score("#save", text[..(text.Length / 2)]).ShouldBeInRange(0d, 1d);
    }
}
