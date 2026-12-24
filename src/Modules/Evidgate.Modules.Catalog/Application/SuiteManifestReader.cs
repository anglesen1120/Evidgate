using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Catalog.Domain;

namespace Evidgate.Modules.Catalog.Application;

/// <summary>A suite as the manifest declares it.</summary>
/// <param name="Slug">Unique inside the manifest.</param>
/// <param name="Name">Display name, used when the suite is created.</param>
/// <param name="Platform">Taxonomy; null keeps the suite's value.</param>
/// <param name="Level">Taxonomy; null keeps the suite's value.</param>
/// <param name="Purpose">Taxonomy; null keeps the suite's value.</param>
/// <param name="Members">Members in manifest order.</param>
/// <param name="Edges">Dependencies between member refs.</param>
internal sealed record ManifestSuite(
    string Slug,
    string Name,
    string? Platform,
    string? Level,
    string? Purpose,
    IReadOnlyList<ManifestMember> Members,
    IReadOnlyList<ManifestEdge> Edges);

/// <summary>A member named by the case's durable id.</summary>
/// <param name="CaseAnnotationId">The <c>evidgate.id</c>.</param>
/// <param name="Ref">The name edges use.</param>
/// <param name="Required">Whether it must pass; null means yes.</param>
internal sealed record ManifestMember(Guid CaseAnnotationId, string? Ref, bool? Required);

/// <summary>One dependency edge.</summary>
/// <param name="Parent">Ref of the prerequisite.</param>
/// <param name="Child">Ref of the dependent.</param>
internal sealed record ManifestEdge(string Parent, string Child);

/// <summary>Reads <c>evidgate.suites.yaml</c>: plain YAML data only, then the <c>suites.v1</c> schema.</summary>
internal sealed class SuiteManifestReader(Lazy<ContractSchemaSet> schemaSet)
{
    private const string SchemaKey = "suites.v1";
    private const string Field = "/suites_manifest";
    private const int MaxDepth = 8;

    // Room for every suite, member and edge the schema allows in a 1 MiB text.
    private const int MaxNodes = 200_000;

    /// <summary>The declared suites, or the 422 that refuses the whole push.</summary>
    /// <param name="yaml">The manifest text.</param>
    public Result<IReadOnlyList<ManifestSuite>> Read(string yaml)
    {
        string json;
        try
        {
            json = StrictYaml.Read(yaml, MaxDepth, MaxNodes)?.ToJsonString() ?? "null";
        }
        catch (StrictYamlException)
        {
            return Refused(Field, "not_plain_yaml", "the suite manifest is not plain YAML data (no anchors, aliases, tags or duplicate keys)");
        }

        using var parsed = JsonDocument.Parse(json);
        var verdict = schemaSet.Value.Validate(SchemaKey, parsed.RootElement);
        if (!verdict.IsValid)
        {
            return Result.Failure<IReadOnlyList<ManifestSuite>>(Error.Invalid(
                "the suite manifest does not match suites.v1",
                [.. verdict.Errors.Take(20).Select(error => new ErrorDetail(Field + TextRules.Brief(error.Path, 128), error.Reason))]));
        }

        var suites = new List<ManifestSuite>();
        var slugs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var suite in parsed.RootElement.GetProperty("suites").EnumerateArray())
        {
            var read = Suite(suite);
            var at = $"{Field}/suites/{suites.Count}";
            if (read is null)
            {
                return Refused(at, "invalid_value", "a suite name or an evidgate.id is not usable");
            }

            // The schema's `$` also matches before a final newline, which the database check then refuses.
            if (!AsciiShape.IsMatch(read.Slug, 2, 63, AsciiShape.LowerAlnum, AsciiShape.LowerAlnumDash, AsciiShape.LowerAlnum))
            {
                return Refused(at + "/slug", "invalid_format", "a suite slug is lower-case letters, digits and inner hyphens");
            }

            if (!slugs.Add(read.Slug))
            {
                return Refused(at + "/slug", "duplicate", "two suites of the manifest share a slug");
            }

            suites.Add(read);
        }

        return Result.Success<IReadOnlyList<ManifestSuite>>(suites);
    }

    private static ManifestSuite? Suite(JsonElement suite)
    {
        var name = suite.GetProperty("name").GetString()!.Trim();
        if (name.Length == 0 || !TextRules.IsClean(name))
        {
            return null;
        }

        var members = new List<ManifestMember>();
        foreach (var member in suite.GetProperty("members").EnumerateArray())
        {
            if (!AnnotationParser.IsCanonicalUuid(member.GetProperty("evidgate.id").GetString()!, out var id))
            {
                return null;
            }

            members.Add(new ManifestMember(id, Text(member, "ref"), member.TryGetProperty("required", out var required) ? required.GetBoolean() : null));
        }

        ManifestEdge[] edges = suite.TryGetProperty("edges", out var declared)
            ? [.. declared.EnumerateArray().Select(edge => new ManifestEdge(Text(edge, "parent")!, Text(edge, "child")!))]
            : [];

        return new ManifestSuite(
            suite.GetProperty("slug").GetString()!,
            name,
            Text(suite, "platform"),
            Text(suite, "level"),
            Text(suite, "purpose"),
            members,
            edges);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() : null;

    private static Result<IReadOnlyList<ManifestSuite>> Refused(string path, string reason, string message) =>
        Result.Failure<IReadOnlyList<ManifestSuite>>(Error.Invalid(message, [new ErrorDetail(path, reason)]));
}
