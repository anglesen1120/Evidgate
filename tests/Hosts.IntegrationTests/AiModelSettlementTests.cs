using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>What the built-in prices settle and hold, in micro-credit, to the exact unit.</summary>
public sealed class AiModelSettlementTests
{
    [Theory]
    [InlineData("claude-haiku-5-5", 1_000, 200, 0, 0, 200)]
    [InlineData("claude-haiku-5-5", 100_000, 100, 0, 0, 10_050)]
    [InlineData("claude-haiku-5-5", 100_001, 100, 0, 0, 50_251)]
    [InlineData("claude-haiku-5-5", 10, 10, 90_000, 20_000, 17_030)]
    [InlineData("claude-sonnet-5-6", 1_000, 500, 10_000, 2_000, 13_000)]
    public void BuiltInPrices_ReportedUsage_SettlesTheExactAmount(
        string model, long input, long output, long cacheRead, long cacheWrite, long expectedMicro) =>
        BuiltIn(model).CostMicro(new HealingLlmUsage(input, output, cacheRead, cacheWrite)).ShouldBe(expectedMicro);

    [Fact]
    public void WorstCase_HigherOutputCeiling_HoldsEveryExtraTokenAtTheOutputPrice()
    {
        var haiku = BuiltIn("claude-haiku-5-5");

        (haiku.WorstCaseMicro(0, 3_000) - haiku.WorstCaseMicro(0, 1_000)).ShouldBe(1_000);
    }

    private static AiModelSpec BuiltIn(string model) =>
        new AiModelCatalog(
                Options.Create(new AiModelCatalogOptions()),
                Options.Create(new HealingProviderOptions { Kind = HealingProviderKind.Anthropic }))
            .SpecOf(model)
            .ShouldNotBeNull();
}
