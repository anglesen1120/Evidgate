using System.Buffers;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;

namespace Evidgate.Modules.Authoring.Application.ManualRuns;

/// <summary>One pinned case as a close froze it: the version tested and the latest result, absent when none exists.</summary>
/// <param name="ManualTestCaseId">The case.</param>
/// <param name="AuthoringVersionId">The version the run pinned.</param>
/// <param name="RunCaseId">The pinned row.</param>
/// <param name="ResultId">The latest result, or null when nothing was recorded.</param>
/// <param name="Status">The latest result's status, or null.</param>
/// <param name="ExecutedAt">The latest result's time as <c>yyyy-MM-ddTHH:mm:ss.ffffffZ</c>, or null.</param>
internal sealed record ManualSnapshotRow(
    Guid ManualTestCaseId,
    Guid AuthoringVersionId,
    Guid RunCaseId,
    Guid? ResultId,
    string? Status,
    string? ExecutedAt);

/// <summary>
/// The frozen results of a closed run and the hash that names them. The hash covers what was tested and found and
/// nothing else: no note, tester, case name or build label, so a later reader recomputes it from the stored rows.
/// </summary>
internal static class ManualEvidenceSnapshot
{
    /// <summary>The results array in ordinal order of the case id, as stored.</summary>
    /// <param name="rows">The pinned cases, in any order.</param>
    internal static string ResultsJson(IEnumerable<ManualSnapshotRow> rows)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteResults(writer, rows);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// <c>sha256:&lt;hex&gt;</c> over the RFC 8785 form of <c>{manual_run_id, release_id, release_components_hash,
    /// results}</c>; the release members are null for an unbound run.
    /// </summary>
    /// <param name="runId">The closed run.</param>
    /// <param name="releaseId">The release it was bound to, or null.</param>
    /// <param name="releaseComponentsHash">The component-set hash taken at close, or null for an unbound run.</param>
    /// <param name="rows">The pinned cases, in any order.</param>
    internal static string ContentHash(
        Guid runId,
        Guid? releaseId,
        string? releaseComponentsHash,
        IEnumerable<ManualSnapshotRow> rows)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("manual_run_id", runId);
            if (releaseId is { } release)
            {
                writer.WriteString("release_id", release);
            }
            else
            {
                writer.WriteNull("release_id");
            }

            if (releaseComponentsHash is null)
            {
                writer.WriteNull("release_components_hash");
            }
            else
            {
                writer.WriteString("release_components_hash", releaseComponentsHash);
            }

            writer.WritePropertyName("results");
            WriteResults(writer, rows);
            writer.WriteEndObject();
        }

        return CanonicalHash.Compute(buffer.WrittenSpan);
    }

    private static void WriteResults(Utf8JsonWriter writer, IEnumerable<ManualSnapshotRow> rows)
    {
        writer.WriteStartArray();
        foreach (var row in rows.OrderBy(r => r.ManualTestCaseId.ToString("D"), StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("manual_test_case_id", row.ManualTestCaseId);
            writer.WriteString("authoring_version_id", row.AuthoringVersionId);
            writer.WriteString("run_case_id", row.RunCaseId);
            WriteNullable(writer, "result_id", row.ResultId?.ToString("D"));
            WriteNullable(writer, "status", row.Status);
            WriteNullable(writer, "executed_at", row.ExecutedAt);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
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
