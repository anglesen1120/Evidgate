using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Canonicalization;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>The pinned AI settings snapshot of a generation row: a saved version or the default template.</summary>
/// <param name="Id">The saved settings row's id, or null for the default template.</param>
/// <param name="VersionNo">The saved version, or 0 for the default template.</param>
/// <param name="ContentHash">The document digest the snapshot is addressed by.</param>
/// <param name="Source">Saved or default template.</param>
/// <param name="Code">The template code of a default-template snapshot, or null.</param>
/// <param name="TemplateVersion">The template version of a default-template snapshot, or null.</param>
internal sealed record SettingsPin(
    Guid? Id,
    int VersionNo,
    string ContentHash,
    string Source,
    string? Code,
    int? TemplateVersion)
{
    /// <summary>The wire object stored in <c>authoring_generation.ai_settings_ref</c>.</summary>
    internal JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["id"] = Id is { } id ? id.ToString("D", System.Globalization.CultureInfo.InvariantCulture) : null,
            ["version_no"] = VersionNo,
            ["content_hash"] = ContentHash,
            ["source"] = Source,
        };

        if (Code is not null)
        {
            json["code"] = Code;
        }

        if (TemplateVersion is { } templateVersion)
        {
            json["template_version"] = templateVersion;
        }

        return json;
    }

    /// <summary>Reads a stored snapshot back; null when its shape is not the one this writer produced.</summary>
    /// <param name="json">The stored JSON text.</param>
    internal static SettingsPin? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var contentHash = ReadString(root, "content_hash");
            var source = ReadString(root, "source");
            if (contentHash is null || source is null || !TryReadInt(root, "version_no", out var versionNo))
            {
                return null;
            }

            var id = ReadString(root, "id");
            Guid? parsedId = id is null
                ? null
                : Guid.TryParseExact(id, "D", out var value) ? value : null;
            if (id is not null && parsedId is null)
            {
                return null;
            }

            int? templateVersion = null;
            if (root.TryGetProperty("template_version", out var templateElement) && templateElement.ValueKind != JsonValueKind.Null)
            {
                if (templateElement.ValueKind != JsonValueKind.Number || !templateElement.TryGetInt32(out var number))
                {
                    return null;
                }

                templateVersion = number;
            }

            return new SettingsPin(parsedId, versionNo, contentHash, source, ReadString(root, "code"), templateVersion);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString() : null;

    private static bool TryReadInt(JsonElement root, string name, out int value)
    {
        value = 0;
        return root.TryGetProperty(name, out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out value);
    }
}

/// <summary>The pinned role profile snapshot of a generation row: a custom version or a seed template.</summary>
/// <param name="Id">The profile id, or the template id for a seed snapshot.</param>
/// <param name="VersionNo">The profile version, or the seed version for a seed snapshot.</param>
/// <param name="ContentHash">The role profile document digest.</param>
/// <param name="Source">Custom or seed.</param>
/// <param name="Code">The seed code of a seed snapshot, or null.</param>
internal sealed record RoleProfilePin(Guid Id, int VersionNo, string ContentHash, string Source, string? Code)
{
    /// <summary>The only source a custom profile version carries.</summary>
    internal const string CustomSource = "custom";

    /// <summary>The only source a platform template snapshot carries.</summary>
    internal const string SeedSource = "seed";

    /// <summary>The source of a run whose request named no profile: the platform prompt alone.</summary>
    internal const string PlatformDefaultSource = "platform_default";

    /// <summary>The source of a run whose action takes no profile.</summary>
    internal const string NoneSource = "none";

    /// <summary>
    /// The stored reference of a run without a role profile: why it has none, and the digest of the platform prompt
    /// that ran, so the run can be reproduced.
    /// </summary>
    /// <param name="spec">The run's action.</param>
    internal static JsonObject Unprofiled(GenerationActionSpec spec) => new()
    {
        ["source"] = spec.Action == GenerationActionSpec.TranslateAction ? NoneSource : PlatformDefaultSource,
        ["content_hash"] = UnprofiledHash(spec),
    };

    /// <summary>The digest of the platform prompt of <paramref name="spec"/>.</summary>
    /// <param name="spec">The run's action.</param>
    internal static string UnprofiledHash(GenerationActionSpec spec) =>
        CanonicalHash.Compute(JsonValue.Create(spec.Instructions).ToJsonString());

    /// <summary>The prompt digest of a stored reference without a profile, or null when it is any other shape.</summary>
    /// <param name="json">The stored JSON text.</param>
    internal static string? UnprofiledHashOf(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && !root.TryGetProperty("id", out _)
                && root.TryGetProperty("source", out var source)
                && source.ValueKind == JsonValueKind.String
                && source.GetString() is PlatformDefaultSource or NoneSource
                && root.TryGetProperty("content_hash", out var hash)
                && hash.ValueKind == JsonValueKind.String
                    ? hash.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The wire object stored in <c>authoring_generation.role_profile_ref</c>.</summary>
    internal JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["id"] = Id.ToString("D", System.Globalization.CultureInfo.InvariantCulture),
            ["version_no"] = VersionNo,
            ["content_hash"] = ContentHash,
            ["source"] = Source,
        };

        if (Code is not null)
        {
            json["code"] = Code;
        }

        return json;
    }

    /// <summary>Reads a stored snapshot back; null when its shape is not the one this writer produced.</summary>
    /// <param name="json">The stored JSON text.</param>
    internal static RoleProfilePin? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!root.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String
                || !Guid.TryParseExact(idElement.GetString(), "D", out var id)
                || !root.TryGetProperty("version_no", out var versionElement) || versionElement.ValueKind != JsonValueKind.Number
                || !versionElement.TryGetInt32(out var versionNo)
                || !root.TryGetProperty("content_hash", out var hashElement) || hashElement.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("source", out var sourceElement) || sourceElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var contentHash = hashElement.GetString();
            var source = sourceElement.GetString();
            if (string.IsNullOrEmpty(contentHash) || string.IsNullOrEmpty(source))
            {
                return null;
            }

            var code = root.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String
                ? codeElement.GetString()
                : null;
            return new RoleProfilePin(id, versionNo, contentHash, source, code);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
