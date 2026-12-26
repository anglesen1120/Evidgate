using System.Text;
using System.Text.Json;
using Corvus.Json;
using Corvus.Json.Validator;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The patch file and the candidate digest against <c>contracts/healing</c>: golden texts and hashes computed outside
/// this code, and the closed schema that refuses anything but one changed locator. No container.
/// </summary>
public sealed class HealingPatchTests
{
    private static readonly string Contracts = Path.Combine(RepositoryPaths.RepoRoot, "contracts", "healing");

    private static readonly JsonSchema Schema = JsonSchema.FromText(
        File.ReadAllText(Path.Combine(Contracts, "healing-patch.v1.json")),
        "https://evidgate.dev/contracts/healing/healing-patch.v1.json",
        new JsonSchema.Options(allowFileSystemAndHttpResolution: false, alwaysAssertFormat: true));

    // candidate_hash_rfc8785
    [Fact]
    public void Candidate_Hash_Rfc8785_EveryGoldenCase_GivesTheSameTextAndHash()
    {
        var cases = Cases("healing-patch.golden.json");
        cases.ShouldNotBeEmpty();

        foreach (var golden in cases)
        {
            var name = golden.GetProperty("name").GetString();
            var patch = Patch(golden.GetProperty("patch"));
            var stored = patch.ToCanonicalUtf8();

            Encoding.UTF8.GetString(stored).ShouldBe(golden.GetProperty("patch_canonical").GetString(), name);
            patch.CandidateHash(
                    golden.GetProperty("context_hash").GetString()!,
                    golden.GetProperty("rule_version").GetString()!)
                .ShouldBe(golden.GetProperty("candidate_hash").GetString(), name);
            using var document = JsonDocument.Parse(stored);
            IsValid(document.RootElement).ShouldBeTrue(name);
        }
    }

    [Fact]
    public void Schema_EveryRefusedCase_IsRefused()
    {
        var cases = Cases("healing-patch.refused.json");
        cases.ShouldNotBeEmpty();

        foreach (var refused in cases)
        {
            IsValid(refused.GetProperty("patch")).ShouldBeFalse(refused.GetProperty("name").GetString());
        }
    }

    [Fact]
    public void CandidateHash_AnyBoundInputChanged_IsAnotherHash()
    {
        var golden = Cases("healing-patch.golden.json")[0];
        var patch = Patch(golden.GetProperty("patch"));
        const string Context = "sha256:context";
        const string Rules = "locator-rules-v1";

        string[] hashes =
        [
            patch.CandidateHash(Context, Rules),
            (patch with { NewLocator = patch.NewLocator with { Name = "Save this order" } })
                .CandidateHash(Context, Rules),
            (patch with { BaseScriptRevision = Guid.CreateVersion7() }).CandidateHash(Context, Rules),
            (patch with { BaseContentHash = "sha256:" + new string('f', 64) }).CandidateHash(Context, Rules),
            patch.CandidateHash("sha256:other", Rules),
            patch.CandidateHash(Context, "locator-rules-v2"),
        ];

        hashes.ShouldBeUnique();
    }

    private static bool IsValid(JsonElement document) => Schema.Validate(document, ValidationLevel.Flag).IsValid;

    private static List<JsonElement> Cases(string file)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Contracts, "fixtures", file)));
        return [.. document.RootElement.GetProperty("cases").EnumerateArray().Select(item => item.Clone())];
    }

    private static HealingPatch Patch(JsonElement patch) => new(
        patch.GetProperty("base_script_revision").GetGuid(),
        patch.GetProperty("base_content_hash").GetString()!,
        patch.GetProperty("step_no").GetInt32(),
        Locator(patch.GetProperty("old_locator")),
        Locator(patch.GetProperty("new_locator")));

    private static PatchLocator Locator(JsonElement locator)
    {
        string? Member(string name) => locator.TryGetProperty(name, out var value) ? value.GetString() : null;

        return new PatchLocator(
            Member("strategy")!, Member("role"), Member("name"), Member("value"),
            locator.GetProperty("exact").GetBoolean());
    }
}
