using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Contracts.Validation;

namespace Evidgate.Modules.Catalog.Domain;

/// <summary>One mapping of a sidecar: a test file and the id it holds.</summary>
/// <param name="FullPath">The repository path of the described file.</param>
/// <param name="Id">The <c>evidgate.id</c>.</param>
/// <param name="Name">The optional display name.</param>
/// <param name="RawKey">The entry as written (<c>file</c>), for the identity trail.</param>
/// <param name="RequirementRef">The optional external requirement, trimmed, or null.</param>
internal sealed record SidecarEntry(string FullPath, Guid Id, string? Name, string RawKey, string? RequirementRef);

/// <summary>A problem found while reading a sidecar.</summary>
/// <param name="Path">The offending path: the described file for an entry, the manifest itself otherwise.</param>
/// <param name="Message">Why.</param>
internal sealed record SidecarProblem(string Path, string Message);

/// <summary>The read of one <c>evidgate.cases.yaml</c>.</summary>
/// <param name="Entries">The usable entries.</param>
/// <param name="Problems">What was refused; each one also holds the sidecar's directory.</param>
/// <param name="Warnings">Entry-level metadata that was dropped; the entry itself is still used and its directory is not held.</param>
internal sealed record SidecarReadResult(
    IReadOnlyList<SidecarEntry> Entries,
    IReadOnlyList<SidecarProblem> Problems,
    IReadOnlyList<SidecarProblem> Warnings);

/// <summary>
/// Reads a per-directory <c>evidgate.cases.yaml</c> (03.1.1-T1.3, TL T55). The file is untrusted input from a
/// customer repository, so it is parsed as <em>data</em>: the YAML event stream is turned into JSON by hand and
/// anchors, aliases, tags and duplicate keys are refused (no alias expansion, no type construction, no
/// billion-laughs), depth and size are capped, and the result is validated against
/// <c>contracts/catalog/sidecar.v1.json</c> before any entry is used. A document that is not valid contributes
/// no entry at all; a valid one contributes one entry per mapping and one problem per entry that names an
/// unusable path.
/// </summary>
internal sealed class SidecarManifestReader(Lazy<ContractSchemaSet> schemaSet)
{
    /// <summary>The file name that marks a sidecar.</summary>
    internal const string FileName = "evidgate.cases.yaml";

    /// <summary>The schema key of <c>contracts/catalog/sidecar.v1.json</c>.</summary>
    internal const string SchemaKey = "sidecar.v1";

    private const int MaxChars = 1024 * 1024;
    private const int MaxDepth = 8;
    private const int MaxNodes = 40_000;

    /// <summary>Reads the sidecar at <paramref name="manifestPath"/>.</summary>
    /// <param name="manifestPath">Repository path of the sidecar; its directory anchors the <c>file</c> values.</param>
    /// <param name="yaml">The text.</param>
    public SidecarReadResult Read(string manifestPath, string yaml)
    {
        ArgumentNullException.ThrowIfNull(yaml);

        if (yaml.Length > MaxChars)
        {
            return Refused(manifestPath, "the sidecar is larger than 1 MiB");
        }

        JsonNode? document;
        try
        {
            document = StrictYaml.Read(yaml, MaxDepth, MaxNodes);
        }
        catch (StrictYamlException exception)
        {
            return Refused(manifestPath, "the sidecar is not plain YAML data: " + Brief(exception.Message));
        }

        if (document is not JsonObject)
        {
            return Refused(manifestPath, "the sidecar must be a mapping with `version` and `cases`");
        }

        using var parsed = JsonDocument.Parse(document.ToJsonString());
        var verdict = schemaSet.Value.Validate(SchemaKey, parsed.RootElement);
        if (!verdict.IsValid)
        {
            var first = verdict.Errors[0];

            return Refused(manifestPath, $"the sidecar breaks sidecar.v1 at '{first.Path}' ({first.Reason})");
        }

        var directory = RepoPath.DirectoryOf(manifestPath);
        var entries = new List<SidecarEntry>();
        var problems = new List<SidecarProblem>();
        var warnings = new List<SidecarProblem>();

        foreach (var node in document["cases"]!.AsArray())
        {
            var item = node!.AsObject();
            var file = item["file"]!.GetValue<string>();
            var id = item["evidgate.id"]!.GetValue<string>();
            var full = RepoPath.Combine(directory, file);

            if (full is null)
            {
                problems.Add(new SidecarProblem(manifestPath, $"entry '{Brief(file)}' is not a path inside the manifest's directory"));
                continue;
            }

            if (!AnnotationParser.IsCanonicalUuid(id, out var guid))
            {
                problems.Add(new SidecarProblem(full, "the evidgate.id of this entry is not a UUID"));
                continue;
            }

            var name = item["name"]?.GetValue<string>();
            if (name is not null && !TextRules.IsClean(name))
            {
                problems.Add(new SidecarProblem(full, "the name of this entry has control, format or malformed Unicode characters"));
                continue;
            }

            // The pointer is metadata: an unusable value drops that one value and warns, while the entry still
            // identifies its case, so a typo can never freeze the directory's cases or change an id.
            var requirement = Requirement(item["requirement"], full, warnings);

            entries.Add(new SidecarEntry(full, guid, name, file, requirement));
        }

        return new SidecarReadResult(entries, problems, warnings);
    }

    private static SidecarReadResult Refused(string manifestPath, string message) =>
        new([], [new SidecarProblem(manifestPath, message)], []);

    /// <summary>
    /// Reads the optional requirement pointer. A string is used as written and a number as its canonical digits, so
    /// an unquoted <c>requirement: 1042</c> still names the requirement; a bare true/false, and defensively any value
    /// the pointer rule refuses, drops the value with a warning on the entry. Null and absent both mean "no pointer".
    /// </summary>
    private static string? Requirement(JsonNode? node, string path, List<SidecarProblem> warnings)
    {
        if (node is null)
        {
            return null;
        }

        string? text = node.GetValueKind() switch
        {
            JsonValueKind.String => node.GetValue<string>(),
            JsonValueKind.Number => node.ToJsonString(),
            _ => null,
        };

        if (text is not null && Taxonomy.TryRequirementRef(text, out var value) && !CatalogSecretRule.NameCarriesSecret(value))
        {
            return value;
        }

        warnings.Add(new SidecarProblem(
            path,
            "the requirement of this entry is not usable: it must be 1..128 characters of A-Z a-z 0-9 . _ : / # - and must not look like a secret (a number is read as its digits)"));

        return null;
    }

    private static string Brief(string text) => TextRules.Brief(text);
}
