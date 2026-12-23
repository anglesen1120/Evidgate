using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>Reads and writes the two reference arrays an accept depends on: <c>output_refs</c> and <c>accepted_refs</c>.</summary>
internal static class AcceptGenerationRefs
{
    /// <summary>One entry of <c>output_refs</c>: a draft the run created.</summary>
    /// <param name="EntityKind">The wire kind name.</param>
    /// <param name="EntityId">The draft's entity id.</param>
    /// <param name="VersionId">The draft version's id.</param>
    /// <param name="VersionNo">The draft version number.</param>
    /// <param name="State">The state the run stored, always <c>draft</c>.</param>
    /// <param name="RequirementRefs">The requirement labels the answer named for this draft; empty when none.</param>
    internal sealed record OutputRef(
        string EntityKind,
        Guid EntityId,
        Guid VersionId,
        int VersionNo,
        string State,
        IReadOnlyList<string> RequirementRefs);

    /// <summary>Parses the generation's <c>output_refs</c>; a malformed entry is skipped rather than trusted.</summary>
    /// <param name="json">The stored JSON text.</param>
    /// <returns>The references the run produced.</returns>
    internal static IReadOnlyList<OutputRef> ParseOutputRefs(string json)
    {
        var refs = new List<OutputRef>();
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "[]" : json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return refs;
        }

        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || !TryReadString(element, "entity_kind", out var kind)
                || !TryReadGuid(element, "entity_id", out var entityId)
                || !TryReadGuid(element, "version_id", out var versionId)
                || !TryReadInt(element, "version_no", out var versionNo)
                || !TryReadString(element, "state", out var state))
            {
                continue;
            }

            refs.Add(new OutputRef(kind, entityId, versionId, versionNo, state, Refs(element)));
        }

        return refs;
    }

    /// <summary>Parses the generation's <c>accepted_refs</c>; null before the first accept.</summary>
    /// <param name="json">The stored JSON text, or null.</param>
    /// <returns>The versions accepted so far.</returns>
    internal static IReadOnlyList<GenerationAcceptedRef> ParseAcceptedRefs(string? json)
    {
        var refs = new List<GenerationAcceptedRef>();
        if (string.IsNullOrWhiteSpace(json))
        {
            return refs;
        }

        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return refs;
        }

        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || !TryReadString(element, "entity_kind", out var kind)
                || !TryReadGuid(element, "entity_id", out var entityId)
                || !TryReadGuid(element, "version_id", out var versionId)
                || !TryReadInt(element, "version_no", out var versionNo))
            {
                continue;
            }

            refs.Add(new GenerationAcceptedRef(kind, entityId, versionId, versionNo));
        }

        return refs;
    }

    /// <summary>Serializes the full <c>accepted_refs</c> array.</summary>
    /// <param name="refs">Every accepted reference, existing ones first.</param>
    /// <returns>The JSON text stored on the generation row.</returns>
    internal static string Serialize(IReadOnlyList<GenerationAcceptedRef> refs)
    {
        ArgumentNullException.ThrowIfNull(refs);

        var array = new JsonArray();
        foreach (var reference in refs)
        {
            array.Add(new JsonObject
            {
                ["entity_kind"] = reference.EntityKind,
                ["entity_id"] = reference.EntityId.ToString("D", CultureInfo.InvariantCulture),
                ["version_id"] = reference.VersionId.ToString("D", CultureInfo.InvariantCulture),
                ["version_no"] = reference.VersionNo,
            });
        }

        return array.ToJsonString();
    }

    // Runs without pins write no member; a malformed one is skipped rather than trusted.
    private static string[] Refs(JsonElement element) =>
        element.TryGetProperty("requirement_refs", out var refs) && refs.ValueKind == JsonValueKind.Array
            ? [.. refs.EnumerateArray()
                .Where(entry => entry.ValueKind == JsonValueKind.String)
                .Select(entry => entry.GetString()!)
                .OfType<string>()]
            : [];

    private static bool TryReadString(JsonElement element, string member, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(member, out var property) || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = property.GetString()!;
        return true;
    }

    private static bool TryReadGuid(JsonElement element, string member, out Guid value)
    {
        value = Guid.Empty;
        return TryReadString(element, member, out var text) && Guid.TryParse(text, out value);
    }

    private static bool TryReadInt(JsonElement element, string member, out int value)
    {
        value = 0;
        return element.TryGetProperty(member, out var property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt32(out value);
    }
}
