using System.Text;
using System.Text.Json;
using Corvus.Json;
using Corvus.Json.Validator;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Modules.Ingestion.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// The strict reading of an outline document. The bytes came from a customer machine, so the server trusts nothing:
/// duplicate members, depth beyond the contract's shape, unstorable text and anything outside the schema are refused,
/// and every name is masked again.
/// </summary>
internal static class IncidentSnapshotDocument
{
    private const string SchemaResource = "Evidgate.Modules.Healing.contracts.evidence.a11y-snapshot.v1.json";
    private const int MaxNameRunes = 200;

    // Root object, node array, node object: the contract nests no deeper.
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false, MaxDepth = 4 };

    private static readonly Lazy<JsonSchema> Schema = new(CompileSchema);

    internal static IncidentSnapshotRead Read(
        byte[] content, IRedactionPipeline redaction, CancellationToken cancellationToken)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(content, Strict);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: a member name that cannot be transcoded, met by the duplicate check.
            return IncidentSnapshotRead.Refused(IncidentSnapshotReason.Invalid);
        }

        using (document)
        {
            var root = document.RootElement;
            if (UnstorableJsonText.HasUnstorableText(root)
                || !Schema.Value.Validate(root, ValidationLevel.Flag).IsValid)
            {
                return IncidentSnapshotRead.Refused(IncidentSnapshotReason.Invalid);
            }

            return Map(root, redaction, cancellationToken);
        }
    }

    private static IncidentSnapshotRead Map(
        JsonElement root, IRedactionPipeline redaction, CancellationToken cancellationToken)
    {
        var elements = root.GetProperty("nodes");
        var nodes = new List<IncidentSnapshotNode>(elements.GetArrayLength());
        var masked = new Dictionary<string, RedactionOutcome>(StringComparer.Ordinal);
        var findings = new List<RedactionFinding>();
        foreach (var element in elements.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = element.TryGetProperty("name", out var raw)
                ? Mask(raw.GetString()!, redaction, masked, findings)
                : null;
            nodes.Add(Node(element, name));
        }

        // The schema check above leaves these three values only.
        var scope = root.GetProperty("scope").GetString() switch
        {
            "page" => IncidentSnapshotScope.Page,
            "page_at_end" => IncidentSnapshotScope.PageAtEnd,
            _ => IncidentSnapshotScope.Element,
        };
        var page = new IncidentSnapshotPage(scope, root.GetProperty("truncated").GetBoolean(), nodes);
        return new IncidentSnapshotRead(page, Reason: null, findings);
    }

    /// <summary>The masked name, or null when the masking refuses it. Repeated names are judged once.</summary>
    private static string? Mask(
        string name,
        IRedactionPipeline redaction,
        Dictionary<string, RedactionOutcome> masked,
        List<RedactionFinding> findings)
    {
        if (!masked.TryGetValue(name, out var outcome))
        {
            outcome = redaction.Redact(name);
            masked.Add(name, outcome);
        }

        findings.AddRange(outcome.Report.Findings);
        if (outcome.Blocked || outcome.Text.Length == 0)
        {
            return null;
        }

        // A marker can be longer than what it replaced, so the contract's cap is applied again.
        return outcome.Text.Length <= MaxNameRunes
            ? outcome.Text
            : UntrustedErrorText.TruncateRunes(outcome.Text, MaxNameRunes);
    }

    private static IncidentSnapshotNode Node(JsonElement element, string? name) =>
        new(
            Number(element, "depth") ?? 0,
            element.GetProperty("role").GetString()!,
            name,
            Number(element, "level"),
            Toggle(element, "checked"),
            Toggle(element, "pressed"),
            element.TryGetProperty("disabled", out _),
            element.TryGetProperty("expanded", out _),
            element.TryGetProperty("selected", out _));

    // The schema's integers include spellings such as 2.0, which GetInt32 refuses.
    private static int? Number(JsonElement element, string member) =>
        element.TryGetProperty(member, out var value) ? (int)value.GetDouble() : null;

    private static IncidentSnapshotToggle? Toggle(JsonElement element, string member)
    {
        if (!element.TryGetProperty(member, out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.True ? IncidentSnapshotToggle.On : IncidentSnapshotToggle.Mixed;
    }

    private static JsonSchema CompileSchema()
    {
        using var stream = typeof(IncidentSnapshotDocument).Assembly.GetManifestResourceStream(SchemaResource)
            ?? throw new InvalidOperationException("the outline schema is missing from the healing module");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return HealingLlmResponseSchema.Compile(reader.ReadToEnd())
            ?? throw new InvalidOperationException("the outline schema of the healing module is empty");
    }
}
