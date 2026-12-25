using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>v0 ranker: class precedence, similarity inside a class, engine and recency ties, nulls and explanations.</summary>
public sealed class IncidentRankerTests
{
    private static readonly string Fingerprint = "sha256:" + new string('a', 64);
    private static readonly DateTimeOffset Base = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly string[] Codes =
    [
        RetrievalExplanation.SameFingerprint, RetrievalExplanation.SameLocator, RetrievalExplanation.LocatorDiffers,
        RetrievalExplanation.SameLocatorName, RetrievalExplanation.NameDiffers, RetrievalExplanation.SameErrorClass,
        RetrievalExplanation.SameEngine,
    ];

    private static IncidentFacts Subject(
        string? locator = "#save-button", string? name = null, string errorClass = "timeout",
        string errorText = "Timeout waiting for the save button", string engine = "playwright") =>
        Facts(Guid.Parse("0197a1b2-0000-7000-8000-0000000000fe"), locator, name, errorClass, errorText, engine, "fp1",
            Fingerprint);

    private static IncidentFacts Facts(
        Guid id,
        string? locator = "#save-button",
        string? name = null,
        string errorClass = "timeout",
        string errorText = "Timeout waiting for the save button",
        string engine = "playwright",
        string fingerprintVersion = "fp1",
        string fingerprint = "",
        DateTimeOffset? createdAt = null)
    {
        var strategy = locator is null ? null : name is null ? "css" : "role";
        return new IncidentFacts(
            id, Guid.Parse("0197a1b2-0000-7000-8000-0000000000aa"), Guid.Parse("0197a1b2-0000-7000-8000-0000000000bb"),
            fingerprint.Length == 0 ? Fingerprint : fingerprint, fingerprintVersion, errorClass, strategy, locator, name,
            locator is null ? null : "click", engine, "test_drift", "model", createdAt ?? Base.AddHours(1), errorText);
    }

    private static Guid Id(int number) => Guid.Parse($"0197a1b2-0000-7000-8000-{number:x12}");

    [Fact]
    public void Rank_InputOrderNeverChangesTheResult()
    {
        var subject = Subject();
        var candidates = new[]
        {
            Facts(Id(1), locator: "#cancel", name: null, errorText: "Timeout waiting for the cancel button"),
            Facts(Id(2), locator: "button", name: "Save", errorText: "different"),
            Facts(Id(3), locator: "#save-button", name: null, errorText: "Timeout waiting for the save button"),
            Facts(Id(4), errorClass: "assertion_mismatch", fingerprint: "sha256:" + new string('b', 64), errorText: ""),
            Facts(Id(5), locator: "#save-button", name: null, errorText: "Timeout waiting for the save button",
                engine: "cypress"),
        };

        var forward = IncidentRanker.Rank(subject, candidates, 20);
        var reversed = IncidentRanker.Rank(subject, [.. candidates.Reverse()], 20);
        var shuffled = IncidentRanker.Rank(subject, [candidates[2], candidates[4], candidates[0], candidates[3], candidates[1]], 20);

        forward.Select(row => row.Facts.Id).ShouldBe(reversed.Select(row => row.Facts.Id));
        forward.Select(row => row.Facts.Id).ShouldBe(shuffled.Select(row => row.Facts.Id));
    }

    [Fact]
    public void Rank_StrongerClassBeatsHigherSimilarity()
    {
        var subject = Subject();
        var sameClass = Facts(Id(1), locator: "#save-button", errorText: "a very different error message");
        var sameErrorClassOnly = Facts(Id(2), fingerprint: "sha256:" + new string('c', 64),
            errorText: "Timeout waiting for the save button");
        var weakestFingerprint = Facts(Id(3), locator: "button", name: "Cancel", errorText: "Timeout waiting for the save button");

        var ranked = IncidentRanker.Rank(subject, [sameErrorClassOnly, weakestFingerprint, sameClass], 20);

        ranked.Select(row => row.Facts.Id).ShouldBe([Id(1), Id(3), Id(2)]);
        ranked.Select(row => row.RankClass).ShouldBe(
            [IncidentRankClass.SameLocator, IncidentRankClass.NameDiffers, IncidentRankClass.SameErrorClass]);
        ranked[0].Similarity.ShouldBeLessThan(ranked[2].Similarity);
    }

    [Fact]
    public void Rank_FingerprintClasses_OrderLocatorThenName()
    {
        var subject = Subject(name: "Save");
        var same = Facts(Id(1), locator: "#save-button", name: "Save", errorText: "x");
        var otherLocator = Facts(Id(2), locator: "link", name: "Save", errorText: "x");
        var otherName = Facts(Id(3), locator: "button", name: "Cancel", errorText: "x");

        var ranked = IncidentRanker.Rank(subject, [otherName, otherLocator, same], 20);

        ranked.Select(row => row.Facts.Id).ShouldBe([Id(1), Id(2), Id(3)]);
        ranked.Select(row => row.RankClass).ShouldBe(
            [IncidentRankClass.SameLocator, IncidentRankClass.LocatorDiffers, IncidentRankClass.NameDiffers]);
        ranked[0].Explanation.ShouldContain(RetrievalExplanation.SameLocator);
        ranked[0].Explanation.ShouldContain(RetrievalExplanation.SameLocatorName);
        ranked[1].Explanation.ShouldContain(RetrievalExplanation.LocatorDiffers);
        ranked[1].Explanation.ShouldNotContain(RetrievalExplanation.SameLocator);
        ranked[1].Explanation.ShouldContain(RetrievalExplanation.SameLocatorName);
        ranked[2].Explanation.ShouldContain(RetrievalExplanation.NameDiffers);
        ranked[2].Explanation.ShouldNotContain(RetrievalExplanation.SameLocatorName);
    }

    [Fact]
    public void Rank_SimilarityOrdersInsideAClass()
    {
        var subject = Subject();
        var near = Facts(Id(1), locator: "#save-button", errorText: "Timeout waiting for the save button to show");
        var far = Facts(Id(2), locator: "#save-button", errorText: "zzzz");

        var ranked = IncidentRanker.Rank(subject, [far, near], 20);

        ranked.Select(row => row.Facts.Id).ShouldBe([Id(1), Id(2)]);
        ranked[0].Similarity.ShouldBeGreaterThan(ranked[1].Similarity);
    }

    [Fact]
    public void Rank_Ties_SameEngineThenNewestThenId()
    {
        var subject = Subject();
        var older = Facts(Id(1), createdAt: Base.AddMinutes(1));
        var newer = Facts(Id(2), createdAt: Base.AddMinutes(2));
        var otherEngineNewest = Facts(Id(3), engine: "cypress", createdAt: Base.AddMinutes(9));
        var earlierId = Facts(Id(4), createdAt: Base.AddMinutes(5));
        var laterId = Facts(Id(5), createdAt: Base.AddMinutes(5));

        var ranked = IncidentRanker.Rank(subject, [older, laterId, otherEngineNewest, newer, earlierId], 20);

        ranked.Select(row => row.Facts.Id).ShouldBe([Id(4), Id(5), Id(2), Id(1), Id(3)]);
    }

    [Fact]
    public void Rank_SubjectAndDuplicateIds_AreReturnedOnce()
    {
        var subject = Subject();
        var candidate = Facts(Id(1));
        var duplicate = Facts(Id(1), createdAt: Base.AddMinutes(2));

        var ranked = IncidentRanker.Rank(subject, [subject, candidate, duplicate], 20);

        ranked.ShouldHaveSingleItem().Facts.Id.ShouldBe(Id(1));
    }

    [Fact]
    public void Rank_ReturnsAtMostK()
    {
        var subject = Subject();
        var candidates = Enumerable.Range(1, 10).Select(i => Facts(Id(i), createdAt: Base.AddMinutes(i))).ToArray();

        IncidentRanker.Rank(subject, candidates, 3).Count.ShouldBe(3);
        IncidentRanker.Rank(subject, candidates, 20).Count.ShouldBe(10);
        IncidentRanker.Rank(subject, candidates, 0).ShouldBeEmpty();
    }

    [Fact]
    public void Rank_NullLocators_AreEqualByValueAndNeverExplained()
    {
        var subject = Subject(locator: null, name: null);
        var bothNull = Facts(Id(1), locator: null, name: null);
        var hasLocator = Facts(Id(2), locator: "#save-button", name: null);

        var ranked = IncidentRanker.Rank(subject, [hasLocator, bothNull], 20);

        ranked.Select(row => row.Facts.Id).ShouldBe([Id(1), Id(2)]);
        ranked[0].RankClass.ShouldBe(IncidentRankClass.SameLocator);
        ranked[0].Explanation.ShouldContain(RetrievalExplanation.SameFingerprint);
        ranked[0].Explanation.ShouldNotContain(RetrievalExplanation.SameLocator);
        ranked[0].Explanation.ShouldNotContain(RetrievalExplanation.SameLocatorName);
        ranked[1].RankClass.ShouldBe(IncidentRankClass.LocatorDiffers);
        ranked[1].Explanation.ShouldContain(RetrievalExplanation.LocatorDiffers);
    }

    [Fact]
    public void Rank_ErrorClassMatchWithoutFingerprint_IsClassFour()
    {
        var subject = Subject(name: null);
        var candidate = Facts(Id(1), locator: "role=button", name: "Save",
            fingerprint: "sha256:" + new string('d', 64));

        var ranked = IncidentRanker.Rank(subject, [candidate], 20);

        ranked.ShouldHaveSingleItem().RankClass.ShouldBe(IncidentRankClass.SameErrorClass);
        ranked[0].Explanation.ShouldContain(RetrievalExplanation.SameErrorClass);
        ranked[0].Explanation.ShouldNotContain(RetrievalExplanation.SameFingerprint);
        ranked[0].Explanation.ShouldNotContain(RetrievalExplanation.LocatorDiffers);
    }

    [Fact]
    public void Rank_DifferentErrorClassAndNoFingerprintMatch_IsDropped()
    {
        var subject = Subject();
        var candidate = Facts(Id(1), errorClass: "assertion_mismatch", fingerprint: "sha256:" + new string('e', 64));

        IncidentRanker.Rank(subject, [candidate], 20).ShouldBeEmpty();
    }

    [Fact]
    public void Rank_EveryRowExplainsItselfFromTheClosedSet_WithBoundedSimilarity()
    {
        var subject = Subject(name: "Save");
        var candidates = new[]
        {
            Facts(Id(1), locator: "button", name: "Save", errorClass: "timeout"),
            Facts(Id(2), locator: "link", name: "Save"),
            Facts(Id(3), locator: "button", name: "Cancel"),
            Facts(Id(4), locator: null, name: null, errorClass: "timeout",
                fingerprint: "sha256:" + new string('f', 64)),
            Facts(Id(5), locator: "button", name: "Save", engine: "cypress", createdAt: Base.AddDays(1)),
        };

        var ranked = IncidentRanker.Rank(subject, candidates, 20);

        ranked.Count.ShouldBe(5);
        foreach (var row in ranked)
        {
            row.Explanation.ShouldNotBeEmpty();
            row.Explanation.ShouldAllBe(code => Codes.Contains(code));
            row.Similarity.ShouldBeInRange(0d, 1d);
        }
    }
}
