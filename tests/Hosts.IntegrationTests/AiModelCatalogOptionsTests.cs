using Evidgate.Modules.Healing.Application;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>The model catalog parser and its boot validator: distinct model ids and positive prices, with a version.</summary>
public sealed class AiModelCatalogOptionsTests
{
    [Fact]
    public void TryParse_ValidPairs_ReturnsModelsInOrder()
    {
        var parsed = AiModelCatalogOptions.TryParse("model-a=1000, model-b=2500", out var models);

        parsed.ShouldBeTrue();
        models.Count.ShouldBe(2);
        models[0].ShouldBe(new AiModel("model-a", 1000));
        models[1].ShouldBe(new AiModel("model-b", 2500));
    }

    [Fact]
    public void TryParse_NullOrBlankCatalog_IsEmptyAndValid()
    {
        AiModelCatalogOptions.TryParse(null, out var missing).ShouldBeTrue();
        missing.ShouldBeEmpty();
        AiModelCatalogOptions.TryParse(" , , ", out var blank).ShouldBeTrue();
        blank.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("model-a")]
    [InlineData("=1000")]
    [InlineData("model-a=")]
    [InlineData("model-a=0")]
    [InlineData("model-a=-1")]
    [InlineData("model-a=+1")]
    [InlineData("model-a=1.5")]
    [InlineData("model-a=9223372036854775808")]
    [InlineData("model-a=1000,model-a=2000")]
    [InlineData("model-a=1000,model-b")]
    public void TryParse_InvalidPair_ReturnsFalse(string catalog)
    {
        AiModelCatalogOptions.TryParse(catalog, out _).ShouldBeFalse();
    }

    [Fact]
    public void TryParse_IdLongerThanLimit_ReturnsFalse()
    {
        var id = new string('m', AiModelCatalogOptions.MaxModelLength + 1);

        AiModelCatalogOptions.TryParse($"{id}=1000", out _).ShouldBeFalse();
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
            .Validate(null, new AiModelCatalogOptions { Catalog = "model-a=1000", CatalogVersion = "v1" });

        result.Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void Validate_UnparseableCatalog_FailsNamingTheCatalogKey()
    {
        var result = new AiModelCatalogOptionsValidator()
            .Validate(null, new AiModelCatalogOptions { Catalog = "model-a", CatalogVersion = "v1" });

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldNotBeNull();
        result.FailureMessage.ShouldContain("EVIDGATE__AUTHORING__GENERATION__ROUTING__CATALOG");
    }

    [Fact]
    public void Validate_CatalogWithoutVersion_FailsNamingTheVersionKey()
    {
        var result = new AiModelCatalogOptionsValidator()
            .Validate(null, new AiModelCatalogOptions { Catalog = "model-a=1000", CatalogVersion = " " });

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldNotBeNull();
        result.FailureMessage.ShouldContain("EVIDGATE__AUTHORING__GENERATION__ROUTING__CATALOGVERSION");
    }
}
