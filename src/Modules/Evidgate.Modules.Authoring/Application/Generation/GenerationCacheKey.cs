using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Canonicalization;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>The hashes and versions that, with the tenant and project, decide whether two generations are the same.</summary>
/// <param name="InputHash">Hash of the generation input.</param>
/// <param name="AiSettingsContentHash">Content hash of the project's AI settings.</param>
/// <param name="RoleProfileContentHash">Content hash of the role profile.</param>
/// <param name="RunNoteHash">Hash of the run note.</param>
/// <param name="Action">The generation action.</param>
/// <param name="OutputKind">The kind of output.</param>
/// <param name="OutputSchemaVersion">Version of the output schema.</param>
/// <param name="PromptVersion">Version of the prompt.</param>
/// <param name="Model">The model the generation runs on.</param>
/// <param name="RedactionVersion">The rule set that masks the inputs before they are sent.</param>
internal sealed record GenerationCacheKeyParts(
    string InputHash,
    string AiSettingsContentHash,
    string RoleProfileContentHash,
    string RunNoteHash,
    string Action,
    string OutputKind,
    string OutputSchemaVersion,
    string PromptVersion,
    string Model,
    string RedactionVersion);

/// <summary>The cache key of a generation: a canonical hash over the tenant, the project and every input part.</summary>
internal static class GenerationCacheKey
{
    /// <summary>The run-note digest of a run without a note.</summary>
    internal static readonly string NoRunNoteHash = CanonicalHash.Compute("null");

    /// <summary>The digest of a redacted run note, or <see cref="NoRunNoteHash"/> without one.</summary>
    /// <param name="redactedNote">The note as stored and sent.</param>
    public static string HashRunNote(string? redactedNote) => redactedNote is null
        ? NoRunNoteHash
        : CanonicalHash.Compute(JsonValue.Create(redactedNote).ToJsonString());

    /// <summary>
    /// <c>sha256:&lt;hex&gt;</c> of the RFC 8785 canonical JSON of the tenant, the project and the parts. Equal input
    /// gives an equal key; a change in any part, the organization or the project gives another.
    /// </summary>
    /// <param name="orgId">The organization.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="parts">The parts.</param>
    /// <returns>The key.</returns>
    public static string Compute(Guid orgId, Guid projectId, GenerationCacheKeyParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("org_id", orgId);
            writer.WriteString("project_id", projectId);
            writer.WriteString("input_hash", parts.InputHash);
            writer.WriteString("ai_settings_content_hash", parts.AiSettingsContentHash);
            writer.WriteString("role_profile_content_hash", parts.RoleProfileContentHash);
            writer.WriteString("run_note_hash", parts.RunNoteHash);
            writer.WriteString("action", parts.Action);
            writer.WriteString("output_kind", parts.OutputKind);
            writer.WriteString("output_schema_version", parts.OutputSchemaVersion);
            writer.WriteString("prompt_version", parts.PromptVersion);
            writer.WriteString("model", parts.Model);
            writer.WriteString("redaction_version", parts.RedactionVersion);
            writer.WriteEndObject();
        }

        return CanonicalHash.Compute(buffer.WrittenSpan);
    }
}
