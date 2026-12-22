using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Security;

namespace Evidgate.Modules.Authoring.Domain;

/// <summary>
/// The immutable content document of a role profile: the five members a custom profile carries, in the
/// composed and trimmed form they are stored and hashed under.
/// </summary>
internal sealed record RoleProfileDocument(
    string Name,
    string Description,
    string Language,
    string StyleInstructions,
    IReadOnlyList<string> AllowedOutputKinds)
{
    /// <summary>The most details one refusal carries.</summary>
    internal const int MaxDetails = 50;

    /// <summary>The document's members, in the order its details are reported.</summary>
    internal static readonly string[] Members =
    [
        "name",
        "description",
        "language",
        "style_instructions",
        "allowed_output_kinds",
    ];

    /// <summary>
    /// Reads and validates one content document. Every text field is NFC-normalised and trimmed before it is
    /// counted, checked for cleanliness and secrets, and only then returned.
    /// </summary>
    /// <param name="content">The content object.</param>
    /// <param name="rootPath">The pointer of the document itself.</param>
    /// <returns>The document, or the details that refuse it.</returns>
    internal static (RoleProfileDocument? Document, IReadOnlyList<ErrorDetail> Details) Parse(
        JsonElement content,
        string rootPath = "/content")
    {
        var details = new Details();

        if (content.ValueKind != JsonValueKind.Object)
        {
            details.Add(rootPath, "invalid");

            return (null, details.ToList());
        }

        RejectUnknownMembers(content, rootPath, details);

        var name = ReadText(content, "name", rootPath, RoleProfileText.MaxNameLength, allowEmpty: false, allowBreaks: false, details);
        var description = ReadText(content, "description", rootPath, RoleProfileText.MaxDescriptionLength, allowEmpty: true, allowBreaks: true, details);
        var language = ReadLanguage(content, rootPath, details);
        var style = ReadText(content, "style_instructions", rootPath, RoleProfileText.MaxStyleInstructionsLength, allowEmpty: true, allowBreaks: true, details);
        var kinds = ReadOutputKinds(content, rootPath, details);

        if (details.Count > 0 || name is null || description is null || language is null || style is null || kinds is null)
        {
            return (null, details.ToList());
        }

        return (new RoleProfileDocument(
            name,
            description,
            language,
            style,
            RoleProfileText.CanonicalOutputKinds(kinds)), []);
    }

    /// <summary>Reads a stored document, already canonical and validated when it was written.</summary>
    /// <param name="content">The stored <c>content</c> object.</param>
    /// <returns>The document.</returns>
    internal static RoleProfileDocument FromStored(JsonElement content)
    {
        if (content.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("a stored role profile content is not a JSON object");
        }

        return new RoleProfileDocument(
            StoredString(content, "name"),
            StoredString(content, "description"),
            StoredString(content, "language"),
            StoredString(content, "style_instructions"),
            RoleProfileText.CanonicalOutputKinds(StoredKinds(content)));
    }

    /// <summary>
    /// The RFC 8785 digest of <c>{"content": document, "retired": flag}</c>: the version's address.
    /// </summary>
    /// <param name="retired">The version's retired flag.</param>
    /// <returns><c>sha256:&lt;lowercase hex&gt;</c>.</returns>
    internal string ContentHash(bool retired)
    {
        var envelope = new JsonObject
        {
            ["content"] = ToJson(),
            ["retired"] = retired,
        };

        return CanonicalHash.Compute(envelope.ToJsonString());
    }

    /// <summary>The document as the stored wire object.</summary>
    internal JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["description"] = Description,
        ["language"] = Language,
        ["style_instructions"] = StyleInstructions,
        ["allowed_output_kinds"] = new JsonArray([.. AllowedOutputKinds.Select(kind => JsonValue.Create(kind))]),
    };

    private static void RejectUnknownMembers(JsonElement content, string rootPath, Details details)
    {
        foreach (var member in content.EnumerateObject())
        {
            string name;
            try
            {
                name = member.Name;
            }
            catch (InvalidOperationException)
            {
                details.Add(rootPath + "/<invalid-member-name>", "invalid_text");
                continue;
            }

            if (!Members.Contains(name, StringComparer.Ordinal))
            {
                details.Add(rootPath + "/" + AuthoringText.Brief(name), "unknown_field");
            }
        }
    }

    private static string? ReadText(
        JsonElement content,
        string name,
        string rootPath,
        int max,
        bool allowEmpty,
        bool allowBreaks,
        Details details)
    {
        var path = rootPath + "/" + name;

        if (!content.TryGetProperty(name, out var member))
        {
            details.Add(path, "required");

            return null;
        }

        if (member.ValueKind != JsonValueKind.String)
        {
            details.Add(path, "invalid");

            return null;
        }

        var text = RoleProfileText.Prepare(member.GetString());
        var count = RoleProfileText.CountCodePoints(text);

        if (count == 0 && !allowEmpty)
        {
            details.Add(path, "required");

            return null;
        }

        if (count > max)
        {
            details.Add(path, "too_long");

            return null;
        }

        if (!RoleProfileText.IsClean(text, allowBreaks))
        {
            details.Add(path, "invalid_text");

            return null;
        }

        if (SecretShape.ProseLooksSecret(text))
        {
            details.Add(path, "secret_value_detected");

            return null;
        }

        return text;
    }

    private static string? ReadLanguage(JsonElement content, string rootPath, Details details)
    {
        var path = rootPath + "/language";

        if (!content.TryGetProperty("language", out var member))
        {
            details.Add(path, "required");

            return null;
        }

        if (member.ValueKind != JsonValueKind.String)
        {
            details.Add(path, "invalid");

            return null;
        }

        var language = member.GetString() ?? string.Empty;

        if (!RoleProfileText.IsSupportedLanguage(language))
        {
            details.Add(path, "not_allowed_value");

            return null;
        }

        return language;
    }

    private static string[]? ReadOutputKinds(JsonElement content, string rootPath, Details details)
    {
        var path = rootPath + "/allowed_output_kinds";

        if (!content.TryGetProperty("allowed_output_kinds", out var member))
        {
            details.Add(path, "required");

            return null;
        }

        if (member.ValueKind != JsonValueKind.Array)
        {
            details.Add(path, "invalid");

            return null;
        }

        var before = details.Count;
        var kinds = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in member.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                details.Add(path, "invalid");
                continue;
            }

            var kind = item.GetString() ?? string.Empty;
            if (!RoleProfileText.IsSupportedOutputKind(kind))
            {
                details.Add(path, "not_allowed_value");
            }
            else if (!seen.Add(kind))
            {
                details.Add(path, "duplicate");
            }
            else
            {
                kinds.Add(kind);
            }
        }

        if (details.Count == before && kinds.Count == 0)
        {
            details.Add(path, "required");
        }

        return details.Count > before || kinds.Count == 0 ? null : [.. kinds];
    }

    private static string StoredString(JsonElement content, string name) =>
        content.TryGetProperty(name, out var member) && member.ValueKind == JsonValueKind.String
            ? member.GetString() ?? string.Empty
            : throw new InvalidOperationException($"a stored role profile content has no string '{name}'");

    private static string[] StoredKinds(JsonElement content)
    {
        if (!content.TryGetProperty("allowed_output_kinds", out var member) || member.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("a stored role profile content has no allowed_output_kinds array");
        }

        return [.. member.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String
            ? item.GetString() ?? string.Empty
            : throw new InvalidOperationException("a stored allowed output kind is not a string"))];
    }

    /// <summary>The ordered, bounded collector of document details.</summary>
    private sealed class Details
    {
        private readonly List<ErrorDetail> _details = [];

        internal int Count => _details.Count;

        internal void Add(string path, string reason)
        {
            if (_details.Count < MaxDetails)
            {
                _details.Add(new ErrorDetail(path, reason));
            }
        }

        internal List<ErrorDetail> ToList() => _details;
    }
}
