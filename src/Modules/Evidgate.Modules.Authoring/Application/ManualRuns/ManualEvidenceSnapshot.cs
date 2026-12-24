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
/// <param name="Files">The files of the latest result, in any order; emptied by expiry, state is never frozen.</param>
internal sealed record ManualSnapshotRow(
    Guid ManualTestCaseId,
    Guid AuthoringVersionId,
    Guid RunCaseId,
    Guid? ResultId,
    string? Status,
    string? ExecutedAt,
    IReadOnlyList<ManualSnapshotFile>? Files = null);

/// <summary>One frozen file of a result: the artifact and the digest its bytes were verified against.</summary>
/// <param name="ArtifactId">The artifact.</param>
/// <param name="Sha256">The declared <c>sha256:</c> digest.</param>
internal sealed record ManualSnapshotFile(Guid ArtifactId, string Sha256);

/// <summary>
/// The frozen results of a closed run and the hash that names them. The hash covers what was tested and found and
/// nothing else: no note, tester, case name or build label, so a later reader recomputes it from the stored rows.
/// </summary>
internal static class ManualEvidenceSnapshot
{
    /// <summary>The canonical form this revision was hashed over; version 2 names the result files.</summary>
    internal const int CanonicalVersion = 2;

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
    /// <c>sha256:&lt;hex&gt;</c> over the RFC 8785 form of <c>{canonical_version, manual_run_id, release_id,
    /// release_components_hash, results}</c>; the release members are null for an unbound run. Version 2 covers the
    /// attached file ids and digests.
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
            writer.WriteNumber("canonical_version", CanonicalVersion);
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
            WriteFiles(writer, row.Files);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteFiles(Utf8JsonWriter writer, IReadOnlyList<ManualSnapshotFile>? files)
    {
        writer.WriteStartArray("files");
        if (files is not null)
        {
            foreach (var file in files.OrderBy(f => f.ArtifactId.ToString("D"), StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("artifact_id", file.ArtifactId);
                writer.WriteString("sha256", file.Sha256);
                writer.WriteEndObject();
            }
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
