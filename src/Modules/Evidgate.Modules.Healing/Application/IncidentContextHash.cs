using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.Modules.Healing.Domain;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The stored locator shape as it enters the content hash: the masked, cut value and name and the validated action.</summary>
/// <param name="Strategy">The locator strategy.</param>
/// <param name="Value">The masked locator value.</param>
/// <param name="Name">The masked accessible name of a role locator, or null.</param>
/// <param name="Action">The validated action or matcher, or null.</param>
internal sealed record IncidentContextLocator(string Strategy, string Value, string? Name, string? Action);

/// <summary>The values the capture writes, as the content hash sees them.</summary>
/// <param name="ErrorText">The masked error text, or null when absent or refused.</param>
/// <param name="ErrorTextTruncated">Whether the error text was cut at the byte cap.</param>
/// <param name="ErrorClass">The failure class.</param>
/// <param name="Locator">The stored locator, or null.</param>
/// <param name="Files">The linked context files.</param>
/// <param name="CaseRevisionId">The case revision the incident pins.</param>
/// <param name="SuiteRevisionId">The suite revision the run was pinned to.</param>
/// <param name="EnvironmentRevisionId">The environment revision the run was pinned to.</param>
internal sealed record IncidentContextBundle(
    string? ErrorText,
    bool ErrorTextTruncated,
    string ErrorClass,
    IncidentContextLocator? Locator,
    IReadOnlyList<IncidentLinkedFile> Files,
    Guid CaseRevisionId,
    Guid SuiteRevisionId,
    Guid EnvironmentRevisionId);

/// <summary>
/// The incident context's content address: <c>sha256:</c> over the RFC 8785 canonical JSON of the versioned bundle.
/// Only stored values enter, so the same stored context always hashes the same.
/// </summary>
internal static class IncidentContextHash
{
    private const int Version = 1;

    internal static string Compute(IncidentContextBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", Version);
            WriteNullable(writer, "error_text", bundle.ErrorText);
            writer.WriteBoolean("error_text_truncated", bundle.ErrorTextTruncated);
            writer.WriteString("error_class", bundle.ErrorClass);
            WriteLocator(writer, bundle.Locator);
            writer.WriteStartArray("files");
            foreach (var file in bundle.Files.OrderBy(file => file.Kind, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("kind", file.Kind);
                writer.WriteString("id", file.Id.ToString("D", CultureInfo.InvariantCulture));
                WriteNullable(writer, "checksum", file.Checksum);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteString("case_revision_id", bundle.CaseRevisionId.ToString("D", CultureInfo.InvariantCulture));
            writer.WriteString("suite_revision_id", bundle.SuiteRevisionId.ToString("D", CultureInfo.InvariantCulture));
            writer.WriteString("environment_revision_id", bundle.EnvironmentRevisionId.ToString("D", CultureInfo.InvariantCulture));
            writer.WriteEndObject();
        }

        return CanonicalHash.Compute(buffer.WrittenSpan);
    }

    private static void WriteLocator(Utf8JsonWriter writer, IncidentContextLocator? locator)
    {
        if (locator is null)
        {
            writer.WriteNull("locator");
            return;
        }

        writer.WriteStartObject("locator");
        writer.WriteString("strategy", locator.Strategy);
        writer.WriteString("value", locator.Value);
        WriteNullable(writer, "name", locator.Name);
        WriteNullable(writer, "action", locator.Action);
        writer.WriteEndObject();
    }

    private static void WriteNullable(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }
}
