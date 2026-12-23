using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Evidgate.Testing;

namespace Tenancy.IntegrationTests;

/// <summary>One reviewed seed as the library document states it.</summary>
internal sealed record RolePromptSeed(
    string Code,
    string OutputKind,
    string Locale,
    string Name,
    string Description,
    string Provenance,
    string ContentHash,
    string Body)
{
    /// <summary>The profile document a clone of this seed starts from.</summary>
    public JsonObject Defaults() => new()
    {
        ["name"] = Name,
        ["description"] = Description,
        ["language"] = Locale,
        ["style_instructions"] = Body,
        ["allowed_output_kinds"] = new JsonArray(OutputKind),
    };
}

/// <summary>Reads the reviewed seed library, the one readable copy of the text the seed migration installs.</summary>
internal static partial class RolePromptSeedSource
{
    public const string LibraryPath = "docs/research/role-prompts-seed-library-v1.md";

    public static IReadOnlyList<RolePromptSeed> Load()
    {
        var document = File.ReadAllText(Path.Combine(RepositoryPaths.RepoRoot, LibraryPath));

        return [.. Entry().Matches(document).Select(match => new RolePromptSeed(
            match.Groups["code"].Value,
            match.Groups["kind"].Value,
            match.Groups["locale"].Value,
            match.Groups["name"].Value,
            match.Groups["description"].Value,
            match.Groups["provenance"].Value,
            match.Groups["hash"].Value,
            match.Groups["body"].Value))];
    }

    [GeneratedRegex(
        @"^### (?<code>\S+) / (?<kind>\S+) / (?<locale>\S+)\n\n- name: (?<name>[^\n]*)\n- description: (?<description>[^\n]*)\n"
        + @"- provenance: (?<provenance>[^\n]*)\n- content_hash: (?<hash>\S+)\n\n```text\n(?<body>.*?)\n```$",
        RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex Entry();
}
