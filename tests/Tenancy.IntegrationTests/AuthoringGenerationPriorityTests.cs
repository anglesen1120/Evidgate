using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The pure half of checklist generation: the priority rule that keeps a model's claim only when the item text
/// matches that level's criterion, and the schema-bound parser that refuses invalid output. No database, no host.
/// </summary>
public sealed class AuthoringGenerationPriorityTests
{
    private static readonly Lazy<ContractSchemaSet> Schemas =
        new(() => ContractSchemaSet.Load(Path.Combine(RepoRoot(), "contracts")));

    private static readonly AiSettingsPriorityCriteria Criteria = new(
        "authentication, session expiry",
        "payment; checkout",
        "report\nlist",
        "documentation");

    [Fact]
    public void Map_KeepsSameLevelPhraseAndIgnoresOtherLevelPhrase()
    {
        GenerationPriority.Map("high", "Checkout fails on empty cart", null, Criteria)
            .ShouldBe(("high", false));
        GenerationPriority.Map("high", "Cart page", "PAYMENT declined", Criteria)
            .ShouldBe(("high", false));

        // A phrase of another level never backs the claim, even though it is present.
        GenerationPriority.Map("high", "Authentication timeout", "Documentation link", Criteria)
            .ShouldBe(("medium", true));
        GenerationPriority.Map("critical", "Payment retry", null, Criteria)
            .ShouldBe(("medium", true));
        GenerationPriority.Map("low", "Report list", null, Criteria)
            .ShouldBe(("medium", true));
    }

    [Fact]
    public void Map_HandlesMissingEvidenceEmptyCriterionAndUnknownValue()
    {
        GenerationPriority.Map(null, "Authentication timeout", null, Criteria)
            .ShouldBe(("medium", true));
        GenerationPriority.Map("urgent", "Authentication timeout", null, Criteria)
            .ShouldBe(("medium", true));
        GenerationPriority.Map("critical", "Authentication timeout", null, Criteria)
            .ShouldBe(("critical", false));

        var empty = new AiSettingsPriorityCriteria("  ,  ;\n ", "payment", "report", "docs");
        GenerationPriority.Map("critical", "Authentication timeout", null, empty)
            .ShouldBe(("medium", true));
        GenerationPriority.Map("critical", "Auth", null, new AiSettingsPriorityCriteria(string.Empty, "", "", ""))
            .ShouldBe(("medium", true));
    }

    [Fact]
    public void Map_MatchesInNfcAndKeepsMediumWithoutFlagWhenBacked()
    {
        var decomposedTitle = "ca\u0301ch\u0302" + " report"; // decomposed "cách report"
        var composed = decomposedTitle.Normalize(System.Text.NormalizationForm.FormC);
        var criteria = new AiSettingsPriorityCriteria("x", "y", composed, "z");

        GenerationPriority.Map("medium", decomposedTitle, null, criteria)
            .ShouldBe(("medium", false));
    }

    [Fact]
    public void Parse_MapsItemsNormalisesTextAndFlagsUnbackedPriority()
    {
        var items = Parse("""
            {"items":[
              {"title":"  Checkout fails  ","description":"de\u0301tail","priority_evidence":"high","requirement_refs":[]},
              {"title":"Plain item","requirement_refs":[]},
              {"title":"Other","description":"Authentication timeout","priority_evidence":"low","requirement_refs":[]}
            ]}
            """);

        items.ShouldNotBeNull();
        items.Count.ShouldBe(3);
        items[0].Title.ShouldBe("  Checkout fails  ");
        items[0].Description.ShouldBe("d\u00e9tail");
        items[0].Priority.ShouldBe("high");
        items[0].PriorityFlagged.ShouldBeFalse();
        items[1].Priority.ShouldBe("medium");
        items[1].PriorityFlagged.ShouldBeTrue();
        items[1].Description.ShouldBeNull();
        items[2].Priority.ShouldBe("medium");
        items[2].PriorityFlagged.ShouldBeTrue();
    }

    [Fact]
    public void Parse_RefusesInvalidDocuments()
    {
        Parse(null).ShouldBeNull();
        Parse("   ").ShouldBeNull();
        Parse("not json").ShouldBeNull();
        Parse("{}").ShouldBeNull();
        Parse("""{"items":[]}""").ShouldBeNull();
        Parse("""{"items":[{"title":"ok","requirement_refs":[]}],"extra":1}""").ShouldBeNull();
        Parse("""{"items":[{"title":"ok","requirement_refs":[],"owner":"qa"}]}""").ShouldBeNull();
        Parse("""{"items":[{"title":"ok","priority_evidence":"urgent","requirement_refs":[]}]}""").ShouldBeNull();
        Parse("""{"items":[{"title":"ok","priority_evidence":"critical","requirement_refs":[]}]}""")
            .ShouldNotBeNull();
    }

    [Fact]
    public void Parse_RefusesZeroAndOneHundredOneItemsAndAcceptsOneHundred()
    {
        Parse(Items(0)).ShouldBeNull();
        Parse(Items(101)).ShouldBeNull();
        Parse(Items(1))!.Count.ShouldBe(1);
        Parse(Items(100))!.Count.ShouldBe(100);
    }

    [Fact]
    public void Parse_RefusesBlankTitle()
    {
        Parse("""{"items":[{"title":"   ","requirement_refs":[]}]}""").ShouldBeNull();
        Parse("""{"items":[{"title":"\t\n","requirement_refs":[]}]}""").ShouldBeNull();
        Parse("""{"items":[{"title":"x","requirement_refs":[]}]}""")!.Count.ShouldBe(1);
    }

    private static IReadOnlyList<ChecklistDraftItem>? Parse(string? content) =>
        ChecklistGenerationOutput.Parse(Schemas.Value, content, Criteria);

    private static string Items(int count)
    {
        var items = string.Join(',', Enumerable.Range(0, count).Select(i => $$"""{"title":"Item {{i}}","requirement_refs":[]}"""));
        return $$"""{"items":[{{items}}]}""";
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Evidgate.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Evidgate.slnx not found above the test output directory");
    }
}
