using System.Text.Json;
using System.Text.Json.Nodes;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// Turns a declared response schema into one the provider's structured output accepts. The provider refuses some
/// keywords with a 400, so constraints are dropped here (the gateway still checks the whole declared schema on the
/// answer) and a schema whose shape cannot be expressed at all is not sent.
/// </summary>
internal static class AnthropicSchemaProjection
{
    private static readonly string[] Dropped =
        ["minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "multipleOf", "maxItems", "uniqueItems"];

    private static readonly string[] Unsupported = ["oneOf", "not", "if", "then", "else"];

    // Where a schema object holds further schemas; every other member is data and is left alone.
    private static readonly string[] SchemaMembers = ["items", "additionalItems", "contains", "propertyNames"];
    private static readonly string[] SchemaLists = ["anyOf", "allOf", "prefixItems"];
    private static readonly string[] SchemaMaps = ["properties", "$defs", "definitions"];

    /// <summary>The schema to send as the output format, or null when it cannot be one.</summary>
    /// <param name="schema">The declared schema text, already compiled by the gateway.</param>
    internal static string? TryProject(string schema)
    {
        try
        {
            var root = JsonNode.Parse(schema);
            return root is JsonObject document && Fits(document, document, []) ? document.ToJsonString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Strips in place while walking; false as soon as anything cannot be expressed. `open` holds the references being
    // expanded, so a schema that reaches itself is found instead of followed forever.
    private static bool Fits(JsonNode? node, JsonObject root, HashSet<string> open)
    {
        if (node is not JsonObject schema)
        {
            return node is JsonValue;
        }

        if (Unsupported.Any(schema.ContainsKey) || (IsObject(schema) && !IsClosed(schema)))
        {
            return false;
        }

        Strip(schema);

        return ReferenceFits(schema, root, open)
            && SchemaMembers.All(member => !schema.TryGetPropertyValue(member, out var child) || Fits(child, root, open))
            && SchemaLists.All(member => schema[member] is not JsonArray list || list.All(child => Fits(child, root, open)))
            && SchemaMaps.All(member => schema[member] is not JsonObject map || map.All(entry => Fits(entry.Value, root, open)));
    }

    private static bool IsObject(JsonObject schema) =>
        schema.ContainsKey("properties")
        || schema["type"] switch
        {
            JsonValue type => type.TryGetValue(out string? name) && name == "object",
            JsonArray types => types.Any(type => type is JsonValue value && value.TryGetValue(out string? name) && name == "object"),
            _ => false,
        };

    private static bool IsClosed(JsonObject schema) =>
        schema["additionalProperties"] is JsonValue value && value.TryGetValue(out bool allowed) && !allowed;

    private static void Strip(JsonObject schema)
    {
        foreach (var keyword in Dropped)
        {
            schema.Remove(keyword);
        }

        if (schema["minItems"] is JsonValue least && (!least.TryGetValue(out int count) || count > 1))
        {
            schema.Remove("minItems");
        }
    }

    // Only a reference into this document can be sent; an outside one would need the provider to fetch it.
    private static bool ReferenceFits(JsonObject schema, JsonObject root, HashSet<string> open)
    {
        if (!schema.TryGetPropertyValue("$ref", out var reference))
        {
            return true;
        }

        if (reference is not JsonValue value
            || !value.TryGetValue(out string? pointer)
            || !pointer.StartsWith("#/", StringComparison.Ordinal)
            || !open.Add(pointer))
        {
            return false;
        }

        JsonNode? target = root;
        foreach (var segment in pointer[2..].Split('/'))
        {
            var name = segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            target = target is JsonObject parent ? parent[name] : null;
        }

        var fits = target is JsonObject && Fits(target, root, open);
        open.Remove(pointer);
        return fits;
    }
}
