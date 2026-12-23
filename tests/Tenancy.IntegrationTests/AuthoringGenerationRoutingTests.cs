using Evidgate.Modules.Authoring.Application.Generation;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The pure half of checklist generation routing: the two size bounds on both sides, a missing or unusable
/// configuration member refusing the route per key, and the cache key over the tenant, project and nine parts.
/// No database and no host.
/// </summary>
public sealed class AuthoringGenerationRoutingTests
{
    private const int MaxChars = 1200;
    private const int MaxItems = 8;

    private static readonly Guid Org = Guid.CreateVersion7();
    private static readonly Guid Project = Guid.CreateVersion7();

    private static readonly GenerationCacheKeyParts Parts = new(
        "sha256:1111",
        "sha256:2222",
        "sha256:3333",
        "sha256:4444",
        "checklist",
        "checklist",
        "v1",
        "v3",
        "small-model",
        "rules-1");

    [Fact]
    public void Resolve_SmallAtEachThresholdBoundAndLargeOnePast()
    {
        var routing = Routing(Valid());

        var atInput = routing.Resolve("checklist", MaxChars, 1);
        atInput.ShouldBe(new GenerationRoute("small", "small-model"));
        routing.Resolve("checklist", MaxChars + 1, 1).ShouldBe(new GenerationRoute("large", "large-model"));

        routing.Resolve("checklist", 1, MaxItems).ShouldBe(new GenerationRoute("small", "small-model"));
        routing.Resolve("checklist", 1, MaxItems + 1).ShouldBe(new GenerationRoute("large", "large-model"));

        routing.Resolve("checklist", 0, 0).ShouldBe(new GenerationRoute("small", "small-model"));
        routing.Resolve("checklist", MaxChars + 1, MaxItems + 1).ShouldBe(new GenerationRoute("large", "large-model"));
    }

    [Fact]
    public void Resolve_TestCaseIsRoutedLikeChecklist()
    {
        var routing = Routing(Valid());

        routing.Resolve("test_case", MaxChars, MaxItems).ShouldBe(new GenerationRoute("small", "small-model"));
        routing.Resolve("test_case", MaxChars + 1, 1).ShouldBe(new GenerationRoute("large", "large-model"));
    }

    [Fact]
    public void Resolve_OtherActionIsNotRouted()
    {
        var routing = Routing(Valid());

        routing.Resolve("publish", 1, 1).ShouldBeNull();
        routing.Resolve("Checklist", 1, 1).ShouldBeNull();
        routing.Resolve(string.Empty, 1, 1).ShouldBeNull();
    }

    [Fact]
    public void Resolve_MissingOrBlankModelFailsClosedPerKey()
    {
        var missingSmall = Valid();
        missingSmall.SmallModel = null;
        Routing(missingSmall).Resolve("checklist", 1, 1).ShouldBeNull();

        var blankSmall = Valid();
        blankSmall.SmallModel = "   ";
        Routing(blankSmall).Resolve("checklist", 1, 1).ShouldBeNull();

        var missingLarge = Valid();
        missingLarge.LargeModel = null;
        Routing(missingLarge).Resolve("checklist", 1, 1).ShouldBeNull();

        var blankLarge = Valid();
        blankLarge.LargeModel = "\t";
        Routing(blankLarge).Resolve("checklist", 1, 1).ShouldBeNull();

        // A missing large model still fails a request the small tier would have served.
        var largeMissingLarge = Valid();
        largeMissingLarge.LargeModel = null;
        Routing(largeMissingLarge).Resolve("checklist", MaxChars + 1, 1).ShouldBeNull();
    }

    [Fact]
    public void Resolve_BlankPublishedModels_FallBackToConfiguredModels()
    {
        var routing = Routing(Valid());

        routing.Resolve("checklist", 1, 1, new GenerationModels(" ", "\t"))
            .ShouldBe(new GenerationRoute("small", "small-model"));
        routing.Resolve("checklist", MaxChars + 1, 1, new GenerationModels(string.Empty, " "))
            .ShouldBe(new GenerationRoute("large", "large-model"));
        routing.Resolve("checklist", 1, 1, new GenerationModels("published-small", ""))
            .ShouldBe(new GenerationRoute("small", "published-small"));
        routing.Resolve("checklist", MaxChars + 1, 1, new GenerationModels(" ", "published-large"))
            .ShouldBe(new GenerationRoute("large", "published-large"));
    }

    [Fact]
    public void Resolve_MissingOrNonPositiveThresholdFailsClosedPerKey()
    {
        var missingChars = Valid();
        missingChars.SmallMaxInputChars = null;
        Routing(missingChars).Resolve("checklist", 1, 1).ShouldBeNull();

        var missingItems = Valid();
        missingItems.SmallMaxScopeItems = null;
        Routing(missingItems).Resolve("checklist", 1, 1).ShouldBeNull();

        foreach (var bad in new[] { 0, -1 })
        {
            var chars = Valid();
            chars.SmallMaxInputChars = bad;
            Routing(chars).Resolve("checklist", 1, 1).ShouldBeNull();

            var items = Valid();
            items.SmallMaxScopeItems = bad;
            Routing(items).Resolve("checklist", 1, 1).ShouldBeNull();
        }
    }

    [Fact]
    public void CacheKey_EqualForEqualInputAndChangesWithEveryPart()
    {
        var baseline = GenerationCacheKey.Compute(Org, Project, Parts);
        baseline.ShouldStartWith("sha256:");
        baseline.Length.ShouldBe("sha256:".Length + 64);
        GenerationCacheKey.Compute(Org, Project, Parts).ShouldBe(baseline);

        var variants = new[]
        {
            Parts with { InputHash = "sha256:other" },
            Parts with { AiSettingsContentHash = "sha256:other" },
            Parts with { RoleProfileContentHash = "sha256:other" },
            Parts with { RunNoteHash = "sha256:other" },
            Parts with { Action = "test_case" },
            Parts with { OutputKind = "test_case" },
            Parts with { OutputSchemaVersion = "v2" },
            Parts with { PromptVersion = "v4" },
            Parts with { Model = "large-model" },
            Parts with { RedactionVersion = "rules-2" },
        };
        foreach (var variant in variants)
        {
            GenerationCacheKey.Compute(Org, Project, variant).ShouldNotBe(baseline);
        }

        GenerationCacheKey.Compute(Guid.CreateVersion7(), Project, Parts).ShouldNotBe(baseline);
        GenerationCacheKey.Compute(Org, Guid.CreateVersion7(), Parts).ShouldNotBe(baseline);
    }

    private static GenerationRoutingOptions Valid() => new()
    {
        SmallModel = "small-model",
        LargeModel = "large-model",
        SmallMaxInputChars = MaxChars,
        SmallMaxScopeItems = MaxItems,
    };

    private static GenerationRouting Routing(GenerationRoutingOptions value) => new(new FixedOptions<GenerationRoutingOptions>(value));

    private sealed class FixedOptions<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
