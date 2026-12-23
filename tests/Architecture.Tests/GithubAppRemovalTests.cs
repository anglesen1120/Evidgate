using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// The platform is neither a GitHub App nor a GitHub sign-in product: no host, secret list, configuration
/// matrix or inventory row asks for an App id, private key, client secret, slug, API base address or OAuth
/// login credential, and the GitHub client building block is gone. The scans keep a Google positive control
/// so an emptied list cannot pass.
/// </summary>
public class GithubAppRemovalTests
{
    /// <summary>The prefix every App setting carried; login settings live under <c>OAUTH__GITHUB</c>.</summary>
    private const string AppPrefix = "EVIDGATE__GITHUB__";

    private const string OAuthLoginPrefix = "EVIDGATE__OAUTH__GITHUB__";

    [Fact]
    public void SecretNames_HoldNoGithubAppOrLoginSecret()
    {
        SecretNames.All.ShouldContain(SecretNames.OidcGoogleClientSecret);
        SecretNames.All.Where(IsGithubKey).ShouldBeEmpty("no GitHub App or login secret is resolved by any host");
    }

    [Fact]
    public void ConfigMatrix_HoldsNoGithubAppOrLoginKey()
    {
        var keys = NamesIn("infra/config-matrix.json", "key");

        keys.ShouldContain("EVIDGATE__OIDC__GOOGLE__CLIENTID");
        keys.Where(IsGithubKey).ShouldBeEmpty("a host would be configured for an App or login path that no longer exists");
    }

    [Fact]
    public void SecretsInventory_HoldsNoGithubAppOrLoginSecret()
    {
        var names = NamesIn("infra/secrets-inventory.json", "name");

        names.ShouldContain(SecretNames.OidcGoogleClientSecret);
        names.Where(IsGithubKey).ShouldBeEmpty("an App or login secret would still be rotated and audited");
    }

    [Fact]
    public void GithubClientBuildingBlock_IsGone()
    {
        var directory = Path.Combine(SolutionLayout.RepoRoot, "src", "BuildingBlocks", "GitHub");
        var sourceFiles = Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.cs*", SearchOption.AllDirectories).ToArray()
            : Array.Empty<string>();

        // A leftover bin/obj folder is not the block; a project or source file is.
        sourceFiles
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ShouldBeEmpty("nothing in the platform calls GitHub's REST API any more");
    }

    [Theory]
    [InlineData("EVIDGATE__GITHUB__PRIVATEKEY", true)]
    [InlineData("evidgate__github__clientsecret", true)]
    [InlineData("EVIDGATE__GITHUB__APPID", true)]
    [InlineData("EVIDGATE__OAUTH__GITHUB__CLIENTSECRET", true)]
    [InlineData("EVIDGATE__OIDC__GOOGLE__CLIENTSECRET", false)]
    public void IsGithubKey_SeparatesGithubSettingsFromGoogleSettings(string name, bool expected)
    {
        IsGithubKey(name).ShouldBe(expected);
    }

    private static bool IsGithubKey(string name) =>
        name.StartsWith(AppPrefix, StringComparison.OrdinalIgnoreCase)
        || name.StartsWith(OAuthLoginPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Every string value of a property named <paramref name="property"/>, at any depth of the document.</summary>
    private static List<string> NamesIn(string relativePath, string property)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(SolutionLayout.RepoRoot, relativePath)));
        var found = new List<string>();
        Collect(document.RootElement, property, found);
        found.Count.ShouldBeGreaterThan(5, $"{relativePath} was not read");

        return found;
    }

    private static void Collect(JsonElement element, string property, List<string> found)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var member in element.EnumerateObject())
                {
                    if (member.Name == property && member.Value.ValueKind == JsonValueKind.String)
                    {
                        found.Add(member.Value.GetString()!);
                    }

                    Collect(member.Value, property, found);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Collect(item, property, found);
                }

                break;
        }
    }
}
