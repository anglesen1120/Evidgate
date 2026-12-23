using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Domain;

namespace Evidgate.Modules.Orchestrator.Application.Runs;

/// <summary>
/// Assembles the <c>config.v1</c> document a run carries from the project's capture options: every contract kind with
/// its effective capture switch, its size cap when one resolves and its declared redaction rules in the reader's order.
/// The result is validated against the schema (its <c>x-max-bytes</c> cap included) before any row is written.
/// </summary>
internal static class RunCaptureConfig
{
    private const string ConfigSchemaKey = ContractSchemaKeys.AdapterConfig;

    /// <summary>
    /// Builds the compact document for <paramref name="runId"/> and validates it. A failure is the 409
    /// <c>capture_config_invalid</c> refusal and carries the schema's details; the caller writes nothing then.
    /// </summary>
    internal static Result<string> Build(
        Guid runId,
        Guid projectId,
        IReadOnlyList<CaptureOptionsKind> kinds,
        ContractSchemaSet schemas)
    {
        var buffer = Write(runId, projectId, kinds);
        var verdict = schemas.Validate(ConfigSchemaKey, buffer.WrittenMemory);
        if (!verdict.IsValid)
        {
            return Result.Failure<string>(OrchestratorErrors.CaptureConfigInvalid(
                [.. verdict.Errors.Select(error => new ErrorDetail(JsonBody.SafePath(error), error.Reason, error.Index))]));
        }

        return Result.Success(Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    /// <summary>
    /// Copies a stored <c>config.v1</c> document to <paramref name="runId"/>: every captured kind, cap and redaction
    /// rule stays as the parent stored it, and only <c>run_id</c> changes, so a rerun never reads current options.
    /// </summary>
    internal static string RewriteRunId(string captureConfig, Guid runId)
    {
        using var document = JsonDocument.Parse(captureConfig);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "run_id", StringComparison.Ordinal))
                {
                    writer.WriteString("run_id", runId);
                }
                else
                {
                    property.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static ArrayBufferWriter<byte> Write(Guid runId, Guid projectId, IReadOnlyList<CaptureOptionsKind> kinds)
    {
        // Relaxed escaping keeps a pattern readable as written: the default encoder would spell '+' or '<' as \uXXXX.
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema_version", 1);
            writer.WriteString("run_id", runId);
            writer.WriteString("project_id", projectId);
            writer.WriteStartObject("kinds");
            foreach (var kind in kinds)
            {
                writer.WriteStartObject(kind.Kind);
                writer.WriteBoolean("capture_enabled", kind.CaptureEnabled);
                if (kind.MaxBytes is { } maxBytes)
                {
                    writer.WriteNumber("max_bytes", maxBytes);
                }

                writer.WriteStartArray("redaction_rules");
                foreach (var rule in kind.RedactionRules)
                {
                    writer.WriteStartObject();
                    writer.WriteString("rule_type", rule.RuleType);
                    writer.WriteString("name_pattern", rule.NamePattern);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return buffer;
    }
}
