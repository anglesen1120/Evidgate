using System.Buffers;
using System.Text.Json;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// The Messages API request body. It carries the model, the output ceiling, the two prompt parts and the output shape,
/// and nothing that identifies a tenant or a user.
/// </summary>
internal static class AnthropicRequestBody
{
    private const string SchemaInstruction =
        "Reply with one JSON document and nothing else. It must be valid against this JSON Schema:\n";

    /// <summary>The UTF-8 bytes to post.</summary>
    /// <param name="request">The call: <c>SystemPrompt</c> is the platform's part, <c>Payload</c> the user's.</param>
    /// <param name="spec">The priced model, which says how an output shape can be asked for.</param>
    /// <param name="maxTokens">The output ceiling the gateway held in the budget.</param>
    internal static ReadOnlyMemory<byte> Build(HealingLlmRequest request, AiModelSpec spec, int maxTokens)
    {
        // A provider that cannot constrain its output, or a schema it would refuse, gets the schema as an instruction.
        var schema = string.IsNullOrWhiteSpace(request.ResponseSchema) ? null : request.ResponseSchema;
        var format = schema is not null && spec.StructuredOutput ? AnthropicSchemaProjection.TryProject(schema) : null;
        var system = schema is null || format is not null
            ? request.SystemPrompt
            : Append(request.SystemPrompt, SchemaInstruction + schema);

        var buffer = new ArrayBufferWriter<byte>(request.Payload.Length + (system?.Length ?? 0) + (schema?.Length ?? 0) + 256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("model", request.Model);
            writer.WriteNumber("max_tokens", maxTokens);
            writer.WriteBoolean("stream", true);
            if (!string.IsNullOrEmpty(system))
            {
                writer.WriteString("system", system);
            }

            writer.WriteStartArray("messages");
            writer.WriteStartObject();
            writer.WriteString("role", "user");
            writer.WriteString("content", request.Payload);
            writer.WriteEndObject();
            writer.WriteEndArray();
            WriteOutputConfig(writer, format, spec.Effort);
            writer.WriteEndObject();
        }

        return buffer.WrittenMemory;
    }

    private static string Append(string? system, string instruction) =>
        string.IsNullOrEmpty(system) ? instruction : $"{system}\n\n{instruction}";

    private static void WriteOutputConfig(Utf8JsonWriter writer, string? format, string? effort)
    {
        if (format is null && effort is null)
        {
            return;
        }

        writer.WriteStartObject("output_config");
        if (format is not null)
        {
            writer.WriteStartObject("format");
            writer.WriteString("type", "json_schema");
            writer.WritePropertyName("schema");
            writer.WriteRawValue(format);
            writer.WriteEndObject();
        }

        if (effort is not null)
        {
            writer.WriteString("effort", effort);
        }

        writer.WriteEndObject();
    }
}
