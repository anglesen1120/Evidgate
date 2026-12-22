using System.Text.Json;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Typed reads of a stored snapshot. Every failure names the field only, never its value: the payload carries user
/// text, and a render error reaches the download response.
/// </summary>
internal static class ReportPayloadReader
{
    internal static JsonElement AsObject(JsonElement element, string field) =>
        element.ValueKind == JsonValueKind.Object ? element : throw Malformed(field);

    /// <summary>The elements of an array of objects; each one is checked before any caller reads a field of it.</summary>
    internal static IReadOnlyList<JsonElement> Objects(JsonElement parent, string name) =>
        Items(parent, name).Select(item => AsObject(item, name)).ToList();

    /// <summary>The elements of an array of scalars, each checked to be a string.</summary>
    internal static IReadOnlyList<string> Strings(JsonElement parent, string name) =>
        Items(parent, name).Select(item => Value(item, name)).ToList();

    internal static string Value(JsonElement element, string field) =>
        element.ValueKind == JsonValueKind.String ? element.GetString()! : throw Malformed(field);

    internal static IReadOnlyList<JsonElement> Items(JsonElement parent, string name)
    {
        var value = Property(parent, name);
        return value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToList() : throw Malformed(name);
    }

    internal static string Text(JsonElement parent, string name) => Value(Property(parent, name), name);

    internal static string? NullableText(JsonElement parent, string name)
    {
        var value = Property(parent, name);
        return value.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => value.GetString(),
            _ => throw Malformed(name),
        };
    }

    internal static int Int(JsonElement parent, string name)
    {
        var value = Property(parent, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : throw Malformed(name);
    }

    /// <summary>A table cell: null is empty, a string is its text as written, a number or boolean its JSON text.</summary>
    internal static string Cell(JsonElement parent, string name)
    {
        var value = Property(parent, name);
        return value.ValueKind switch
        {
            JsonValueKind.Null => string.Empty,
            JsonValueKind.String => value.GetString()!,
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => throw Malformed(name),
        };
    }

    internal static JsonElement Property(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) ? value : throw Malformed(name);

    internal static ReportRenderException Malformed(string field) =>
        new("malformed_payload", $"the snapshot field '{field}' is missing or has the wrong type");
}
