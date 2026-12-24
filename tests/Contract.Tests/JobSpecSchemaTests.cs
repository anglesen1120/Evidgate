using System.Text.Json;
using Evidgate.Modules.Evidence.Contracts;
using Shouldly;
using Xunit;

namespace Contract.Tests;

/// <summary>
/// Structural invariants of <c>contracts/schemas/jobspec.v1.json</c> the corpus cannot
/// express as single-document verdicts: the closed artifact-kind list stays in step with
/// <see cref="ArtifactKinds.All"/> minus the two reviewer-upload kinds, and every object,
/// string and array subschema carries the bound its author intended. A missing bound
/// silently widens what an agent may be handed and what it may collect.
/// </summary>
public sealed class JobSpecSchemaTests
{
    private const string SchemaKey = "jobspec.v1";

    [Fact]
    public void JobSpecSchema_PinsArtifactKinds_And_BoundsEveryObjectStringAndArray()
    {
        var file = Path.Combine(ContractPaths.ContractsDirectory, "schemas", SchemaKey + ".json");
        using var document = JsonDocument.Parse(File.ReadAllText(file));
        var root = document.RootElement;

        var declaredKinds = root.GetProperty("properties").GetProperty("artifact_policy")
            .GetProperty("properties").GetProperty("kinds").GetProperty("items")
            .GetProperty("enum").EnumerateArray().Select(value => value.GetString()).ToArray();
        var expectedKinds = ArtifactKinds.All
            .Where(kind => kind != ArtifactKinds.RequirementDocument && kind != ArtifactKinds.RequirementImage)
            .ToArray();
        declaredKinds.ShouldBe(expectedKinds);

        var problems = new List<string>();
        Inspect(root, root, "#", problems, []);
        problems.ShouldBeEmpty(string.Join("; ", problems));
    }

    /// <summary>
    /// Walks one schema node: local <c>$ref</c> targets are inspected in place, then the
    /// node's own bounds and its child subschemas. The root's <c>$defs</c> are reached from here.
    /// </summary>
    private static void Inspect(
        JsonElement root,
        JsonElement node,
        string path,
        List<string> problems,
        HashSet<string> visitedRefs)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (node.TryGetProperty("$ref", out var refProperty))
        {
            InspectRef(root, refProperty.GetString() ?? string.Empty, path, problems, visitedRefs);
            return;
        }

        CheckNodeBounds(node, path, problems);

        foreach (var keyword in new[] { "properties", "patternProperties", "$defs", "dependentSchemas" })
        {
            InspectMap(node, keyword, root, path, problems, visitedRefs);
        }

        foreach (var keyword in new[] { "items", "additionalProperties", "not", "if", "then", "else", "contains", "propertyNames" })
        {
            if (node.TryGetProperty(keyword, out var subschema) && subschema.ValueKind == JsonValueKind.Object)
            {
                Inspect(root, subschema, $"{path}/{keyword}", problems, visitedRefs);
            }
        }

        foreach (var keyword in new[] { "items", "allOf", "anyOf", "oneOf", "prefixItems" })
        {
            if (node.TryGetProperty(keyword, out var list) && list.ValueKind == JsonValueKind.Array)
            {
                InspectList(list, keyword, root, path, problems, visitedRefs);
            }
        }
    }

    /// <summary>Follows a local <c>$ref</c> once; a non-local target is itself a finding.</summary>
    private static void InspectRef(
        JsonElement root,
        string reference,
        string path,
        List<string> problems,
        HashSet<string> visitedRefs)
    {
        if (!reference.StartsWith("#/", StringComparison.Ordinal))
        {
            problems.Add($"{path}: non-local $ref '{reference}'");
            return;
        }

        if (visitedRefs.Add(reference))
        {
            Inspect(root, ResolveLocalRef(root, reference), reference, problems, visitedRefs);
        }
    }

    /// <summary>Objects close their member set, strings are length-bounded unless closed by enum/const, arrays cap their count.</summary>
    private static void CheckNodeBounds(JsonElement node, string path, List<string> problems)
    {
        var type = node.TryGetProperty("type", out var typeProperty) && typeProperty.ValueKind == JsonValueKind.String
            ? typeProperty.GetString()
            : null;
        if ((type == "object" || node.TryGetProperty("properties", out _))
            && (!node.TryGetProperty("additionalProperties", out var additional)
                || additional.ValueKind != JsonValueKind.False))
        {
            problems.Add($"{path}: object without additionalProperties:false");
        }

        if (type == "string"
            && !node.TryGetProperty("maxLength", out _)
            && !node.TryGetProperty("enum", out _)
            && !node.TryGetProperty("const", out _))
        {
            problems.Add($"{path}: string without maxLength");
        }

        if (type == "array" && !node.TryGetProperty("maxItems", out _))
        {
            problems.Add($"{path}: array without maxItems");
        }
    }

    private static void InspectMap(
        JsonElement node,
        string keyword,
        JsonElement root,
        string path,
        List<string> problems,
        HashSet<string> visitedRefs)
    {
        if (!node.TryGetProperty(keyword, out var map) || map.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var member in map.EnumerateObject())
        {
            Inspect(root, member.Value, $"{path}/{keyword}/{member.Name}", problems, visitedRefs);
        }
    }

    private static void InspectList(
        JsonElement list,
        string keyword,
        JsonElement root,
        string path,
        List<string> problems,
        HashSet<string> visitedRefs)
    {
        var index = 0;
        foreach (var element in list.EnumerateArray())
        {
            Inspect(root, element, $"{path}/{keyword}/{index}", problems, visitedRefs);
            index++;
        }
    }

    /// <summary>Resolves a local <c>#/...</c> pointer against the schema root (RFC 6901 unescaping).</summary>
    private static JsonElement ResolveLocalRef(JsonElement root, string reference)
    {
        var current = root;
        foreach (var rawSegment in reference[2..].Split('/'))
        {
            var segment = rawSegment.Replace("~1", "/", StringComparison.Ordinal)
                .Replace("~0", "~", StringComparison.Ordinal);
            current = current.GetProperty(segment);
        }

        return current;
    }
}
