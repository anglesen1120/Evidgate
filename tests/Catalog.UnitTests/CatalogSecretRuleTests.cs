using Evidgate.Modules.Catalog.Domain;
using Shouldly;
using Xunit;

namespace Catalog.UnitTests;

/// <summary>The catalog name rule: ordinary names, repo paths, UUIDs and git object ids pass; credential-shaped runs do not.</summary>
public sealed class CatalogSecretRuleTests
{
    private const string GitHubToken = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";
    private const string Sha1 = "a3f1c9e0b2d4f6a8c0e2b4d6f8a0c2e4b6d8f0a2";

    [Theory]
    [InlineData("orders")]
    [InlineData("checkout-flow-2024")]
    [InlineData("fixtures/catalog/users.seed.sql")]
    [InlineData("fixtures/orders/seed.sql")]
    [InlineData("0190f3a2-7b1c-7a4e-9d2b-3c4f5a6b7c8d")]
    [InlineData(Sha1)]
    [InlineData("a3f1c9e0b2d4f6a8c0e2b4d6f8a0c2e4b6d8f0a2c4e6a8b0d2f4a6c8e0b2d4f6")]
    [InlineData("seed-" + Sha1)]
    [InlineData("users@" + Sha1)]
    [InlineData("github.com:acme/r#" + Sha1)]
    [InlineData("fixtures/seed_" + Sha1 + ".sql")]
    [InlineData("${{ secrets.NAME }}")]
    [InlineData("${{ secrets.API_TOKEN }}")]
    [InlineData("${{secrets.STAGING_SEED_ACCESS_TOKEN}}")]
    [InlineData("${{ secrets.STAGING_CHECKOUT_PAYMENTS_DATABASE_PASSWORD }}")]
    [InlineData("${{ secrets.DATABASEPASSWORD }}")]
    [InlineData("${{ secrets.STAGING_OAUTH2_CLIENT_PASSWORD }}")]
    [InlineData("${{ secrets.CLIENT_SECRET }}")]
    [InlineData("fixtures/oauth/access_token.json")]
    [InlineData("fixtures/oauth/client_secret_rotation.sql")]
    [InlineData("secret:NAME")]
    [InlineData("v1")]
    public void NameCarriesSecret_AnAcceptedName_ReturnsFalse(string value) =>
        CatalogSecretRule.NameCarriesSecret(value).ShouldBeFalse();

    [Theory]
    [InlineData(GitHubToken)]
    [InlineData("fixtures/catalog/" + GitHubToken)]
    [InlineData("prefix-" + GitHubToken)]
    [InlineData("0123456789abcdef0123456789abcdef")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("token=hunter2")]
    [InlineData("Bearer abcdef1234567890")]
    [InlineData("secret:" + GitHubToken)]
    [InlineData("ghp_" + Sha1)]
    [InlineData("fixtures/glpat-" + Sha1)]
    [InlineData("x/sk-" + Sha1)]
    [InlineData("${{ secrets." + GitHubToken + " }}")]
    [InlineData("${{ secrets.A }} " + GitHubToken)]
    [InlineData("access_token=hunter2")]
    [InlineData("client_secret=hunter2")]
    [InlineData("client_secret =hunter2")]
    [InlineData("client_secret: Winter2026!")]
    [InlineData("access_token 9f8Kd2mQx7Lp")]
    [InlineData("client_secrets:hunter2")]
    [InlineData("client_secret:" + Sha1)]
    [InlineData("password:" + Sha1)]
    [InlineData("api-key-" + Sha1)]
    [InlineData("${{ secrets._" + Sha1 + " }}")]
    [InlineData("${{ secrets." + "AKIA" + "ABCDEFGH12345678 }}")]
    public void NameCarriesSecret_ASecretShapedValue_ReturnsTrue(string? value) =>
        CatalogSecretRule.NameCarriesSecret(value).ShouldBeTrue();

    [Fact]
    public void NameCarriesSecret_NullOrEmpty_ReturnsFalse()
    {
        CatalogSecretRule.NameCarriesSecret(null).ShouldBeFalse();
        CatalogSecretRule.NameCarriesSecret(string.Empty).ShouldBeFalse();
    }

    [Fact]
    public void NameCarriesSecret_FortyAndSixtyFourHex_AreAccepted_GitObjectIds()
    {
        CatalogSecretRule.NameCarriesSecret(new string('a', 40)).ShouldBeFalse();
        CatalogSecretRule.NameCarriesSecret(new string('f', 64)).ShouldBeFalse();
    }

    [Fact]
    public void NameCarriesSecret_HexRunOtherThanGitObjectId_IsRefused()
    {
        CatalogSecretRule.NameCarriesSecret(new string('a', 39)).ShouldBeTrue();
        CatalogSecretRule.NameCarriesSecret(new string('a', 63)).ShouldBeTrue();
    }

    [Theory]
    [InlineData("https://staging.example.com/api/v1/users")]
    [InlineData("https://staging.example.com/tests/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("https://staging.example.com/fixtures/catalog/users.seed.sql")]
    public void UrlPathCarriesSecret_ACleanUrlPath_ReturnsFalse(string url) =>
        CatalogSecretRule.UrlPathCarriesSecret(new Uri(url)).ShouldBeFalse();

    [Theory]
    [InlineData("https://staging.example.com/" + GitHubToken)]
    [InlineData("https://staging.example.com/api/" + GitHubToken + "/status")]
    [InlineData("https://staging.example.com/%67%68%70%5Fabcdefghijklmnopqrstuvwxyz0123456789")]
    public void UrlPathCarriesSecret_ATokenInThePath_ReturnsTrue(string url) =>
        CatalogSecretRule.UrlPathCarriesSecret(new Uri(url)).ShouldBeTrue();
}
