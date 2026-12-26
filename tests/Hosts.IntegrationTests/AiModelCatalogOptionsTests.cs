using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// The model catalog parser and its boot validator: every entry carries its prices, its output limit and where the
/// prices were read, and anything else stops the boot.
/// </summary>
public sealed class AiModelCatalogOptionsTests
{
    private const string Entry =
        """
        {"model":"model-a","inputUsdPerMTok":0.1,"outputUsdPerMTok":0.5,"cacheReadUsdPerMTok":0.01,
         "cacheWriteUsdPerMTok":0.125,"maxOutputTokens":1000,"structuredOutput":true,
         "priceDate":"2026-01-02","priceSource":"https://prices.example/models"}
        """;

    [Fact]
    public void TryParse_PricedEntries_ReturnsModelsInOrder()
    {
        var stepped = Entry.Replace("model-a", "model-b", StringComparison.Ordinal).Replace(
            "\"maxOutputTokens\"",
            "\"longPrompt\":{\"aboveTokens\":100000,\"inputUsdPerMTok\":0.5,\"outputUsdPerMTok\":2.5,"
            + "\"cacheReadUsdPerMTok\":0.05,\"cacheWriteUsdPerMTok\":0.625},\"effort\":\"low\",\"maxOutputTokens\"",
            StringComparison.Ordinal);

        var parsed = AiModelCatalogOptions.TryParse($"[{Entry},{stepped}]", out var models);

        parsed.ShouldBeTrue();
        models.Count.ShouldBe(2);
        models[0].ShouldBe(new AiModelSpec(
            "model-a", new AiTokenPrices(0.1m, 0.5m, 0.01m, 0.125m), null, null, 1000, true, null));
        models[1].ShouldBe(new AiModelSpec(
            "model-b",
            new AiTokenPrices(0.1m, 0.5m, 0.01m, 0.125m),
            100_000,
            new AiTokenPrices(0.5m, 2.5m, 0.05m, 0.625m),
            1000,
            true,
            "low"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void TryParse_NullOrBlankCatalog_IsEmptyAndValid(string? catalog)
    {
        AiModelCatalogOptions.TryParse(catalog, out var models).ShouldBeTrue();

        models.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("\"inputUsdPerMTok\":0.1,", "")]
    [InlineData("\"outputUsdPerMTok\":0.5,", "")]
    [InlineData("\"cacheReadUsdPerMTok\":0.01,", "")]
    [InlineData("\"cacheWriteUsdPerMTok\":0.125,", "")]
    [InlineData("\"maxOutputTokens\":1000,", "")]
    [InlineData("\"priceDate\":\"2026-01-02\",", "")]
    [InlineData(",\"priceSource\":\"https://prices.example/models\"", "")]
    [InlineData("https://prices.example", "http://prices.example")]
    [InlineData("https://prices.example/models", "a price list")]
    [InlineData("\"inputUsdPerMTok\":0.1", "\"inputUsdPerMTok\":0")]
    [InlineData("\"outputUsdPerMTok\":0.5", "\"outputUsdPerMTok\":-0.5")]
    [InlineData("\"outputUsdPerMTok\":0.5", "\"outputUsdPerMTok\":10001")]
    [InlineData("\"maxOutputTokens\":1000", "\"maxOutputTokens\":0")]
    [InlineData("\"model\":\"model-a\"", "\"model\":\" model-a\"")]
    [InlineData("\"model\":\"model-a\"", "\"model\":\"\"")]
    [InlineData("\"structuredOutput\":true", "\"structuredOutput\":true,\"effort\":\"max\"")]
    [InlineData("\"structuredOutput\":true", "\"structuredOutput\":true,\"priceNote\":\"list\"")]
    [InlineData("\"structuredOutput\":true", "\"structuredOutput\":true,\"inputUsdPerMTok\":0.2")]
    public void TryParse_EntryMissingOrMisstatingAField_ReturnsFalse(string field, string replacement)
    {
        var compact = string.Concat(Entry.Split('\n').Select(line => line.Trim()));
        compact.ShouldContain(field);

        var parsed = AiModelCatalogOptions.TryParse(
            $"[{compact.Replace(field, replacement, StringComparison.Ordinal)}]", out var models);

        parsed.ShouldBeFalse();
        models.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("model-a=1000")]
    [InlineData("{}")]
    [InlineData("[null]")]
    public void TryParse_NotAnArrayOfEntries_ReturnsFalse(string catalog)
    {
        AiModelCatalogOptions.TryParse(catalog, out _).ShouldBeFalse();
    }

    [Fact]
    public void TryParse_ModelListedTwice_ReturnsFalse()
    {
        AiModelCatalogOptions.TryParse($"[{Entry},{Entry}]", out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData(AiModelCatalogOptions.MaxModelLength, true)]
    [InlineData(AiModelCatalogOptions.MaxModelLength + 1, false)]
    public void TryParse_ModelIdLength_IsBounded(int length, bool accepted)
    {
        var entry = Entry.Replace("model-a", new string('m', length), StringComparison.Ordinal);

        AiModelCatalogOptions.TryParse($"[{entry}]", out _).ShouldBe(accepted);
    }

    [Fact]
    public void Validate_WithoutCatalog_SucceedsWithoutVersion()
    {
        var result = new AiModelCatalogOptionsValidator()
            .Validate(null, new AiModelCatalogOptions { Catalog = " ", CatalogVersion = null });

        result.Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void Validate_ValidCatalogWithVersion_Succeeds()
    {
        var result = new AiModelCatalogOptionsValidator()
            .Validate(null, new AiModelCatalogOptions { Catalog = $"[{Entry}]", CatalogVersion = "v1" });

        result.Succeeded.ShouldBeTrue();
    }

    [Theory]
    [InlineData("model-a=1000")]
    [InlineData("[]")]
    public void Validate_UnusableCatalog_FailsNamingTheCatalogKey(string catalog)
    {
        var result = new AiModelCatalogOptionsValidator()
            .Validate(null, new AiModelCatalogOptions { Catalog = catalog, CatalogVersion = "v1" });

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldNotBeNull();
        result.FailureMessage.ShouldContain("EVIDGATE__AUTHORING__GENERATION__ROUTING__CATALOG");
    }

    [Fact]
    public void Validate_CatalogWithoutVersion_FailsNamingTheVersionKey()
    {
        var result = new AiModelCatalogOptionsValidator()
            .Validate(null, new AiModelCatalogOptions { Catalog = $"[{Entry}]", CatalogVersion = " " });

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldNotBeNull();
        result.FailureMessage.ShouldContain("EVIDGATE__AUTHORING__GENERATION__ROUTING__CATALOGVERSION");
    }
}
