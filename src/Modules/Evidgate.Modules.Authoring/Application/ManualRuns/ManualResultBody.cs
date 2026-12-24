using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Application.ManualRuns;

/// <summary>One parsed <c>POST /v1/manual-runs/{r}/results</c> body.</summary>
/// <param name="RunCaseId">The pinned case of the run the result names.</param>
/// <param name="Status"><c>passed</c>, <c>failed</c>, <c>blocked</c> or <c>skipped</c>.</param>
/// <param name="Note">The NFC-composed note, or null when none was sent.</param>
/// <param name="ArtifactIds">The distinct files to attach, or empty when none were sent.</param>
internal sealed record ManualResultRequest(Guid RunCaseId, string Status, string? Note, IReadOnlyList<Guid> ArtifactIds);

/// <summary>The member names and value rules of the result-append and release-bind bodies.</summary>
internal static class ManualResultBody
{
    /// <summary>The longest note after composition: 4000 code points, the column CHECK's bound.</summary>
    internal const int MaximumNoteCodePoints = 4000;

    /// <summary>The members <c>POST /v1/manual-runs/{r}/results</c> accepts; any other is refused.</summary>
    internal static readonly string[] ResultMembers = ["run_case_id", "status", "note", "artifact_ids"];

    /// <summary>The most files one result may attach.</summary>
    internal const int MaximumArtifactIds = 10;

    /// <summary>The members <c>POST /v1/manual-runs/{r}/release</c> accepts; any other is refused.</summary>
    internal static readonly string[] ReleaseMembers = ["release_id"];

    /// <summary>The four outcomes a tester records.</summary>
    internal static readonly string[] Statuses = ["passed", "failed", "blocked", "skipped"];

    /// <summary>Reads the result body member by member, answering the first refusal.</summary>
    /// <param name="body">The strict JSON object the route read.</param>
    /// <param name="request">The parsed request when accepted.</param>
    internal static Error? ParseResult(JsonElement body, out ManualResultRequest request)
    {
        request = default!;

        if (ManualCaseBody.RequiredId(body, "run_case_id", out var runCaseId) is { } idError)
        {
            return idError;
        }

        if (RequiredStatus(body, out var status) is { } statusError)
        {
            return statusError;
        }

        if (OptionalNote(body, out var note) is { } noteError)
        {
            return noteError;
        }

        if (OptionalArtifactIds(body, out var artifactIds) is { } idsError)
        {
            return idsError;
        }

        request = new ManualResultRequest(runCaseId, status, note, artifactIds);
        return null;
    }

    /// <summary>
    /// The optional files to attach: absent or null is none, an array of 1..10 distinct uuids otherwise. Every
    /// later check of whether a file may be linked answers one reason, so a bad shape is all this member refuses.
    /// </summary>
    /// <param name="body">The request body.</param>
    /// <param name="artifactIds">The distinct ids, or empty.</param>
    internal static Error? OptionalArtifactIds(JsonElement body, out Guid[] artifactIds)
    {
        artifactIds = [];

        if (!body.TryGetProperty("artifact_ids", out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            return AuthoringErrors.Invalid("/artifact_ids", "invalid_type", "artifact_ids must be an array of uuids");
        }

        var count = value.GetArrayLength();
        if (count < 1 || count > MaximumArtifactIds)
        {
            return AuthoringErrors.Invalid(
                "/artifact_ids",
                "out_of_range",
                $"artifact_ids must hold between 1 and {MaximumArtifactIds} distinct ids");
        }

        var seen = new HashSet<Guid>(count);
        var list = new List<Guid>(count);
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var id))
            {
                return AuthoringErrors.Invalid("/artifact_ids", "invalid_value", "artifact_ids must hold uuids");
            }

            if (!seen.Add(id))
            {
                return AuthoringErrors.Invalid("/artifact_ids", "duplicate", "artifact_ids must be distinct");
            }

            list.Add(id);
        }

        artifactIds = [.. list];
        return null;
    }

    /// <summary>A required outcome of <see cref="Statuses"/>.</summary>
    /// <param name="body">The request body.</param>
    /// <param name="status">The status when accepted.</param>
    internal static Error? RequiredStatus(JsonElement body, out string status)
    {
        status = string.Empty;

        if (!body.TryGetProperty("status", out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return Error.Invalid("status is required", [new ErrorDetail("/status", "required")]);
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            return Error.Invalid("status must be a string", [new ErrorDetail("/status", "invalid_type")]);
        }

        status = value.GetString()!;

        return Statuses.Contains(status, StringComparer.Ordinal)
            ? null
            : Error.Invalid(
                "status is one of passed, failed, blocked or skipped",
                [new ErrorDetail("/status", "value_invalid")]);
    }

    /// <summary>
    /// An optional note: absent or null is none, anything else is 1..4000 code points after NFC composition, and a
    /// NUL or unpaired surrogate is refused before the normaliser can throw on it. The composed text is what is stored
    /// and returned.
    /// </summary>
    /// <param name="body">The request body.</param>
    /// <param name="note">The composed note, or null.</param>
    internal static Error? OptionalNote(JsonElement body, out string? note)
    {
        note = null;

        if (!body.TryGetProperty("note", out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            return Error.Invalid("note must be a string or null", [new ErrorDetail("/note", "invalid_type")]);
        }

        var raw = value.GetString()!;
        if (!RequirementRules.IsStorable(raw))
        {
            return Error.Invalid("note holds a NUL or an unpaired surrogate", [new ErrorDetail("/note", "invalid_text")]);
        }

        // The database stores NFC and counts code points after composition, so a decomposed text is composed first.
        var composed = AuthoringText.Normalize(raw) ?? string.Empty;
        if (AuthoringText.CodePointLength(composed) == 0)
        {
            return Error.Invalid("note must be 1..4000 characters", [new ErrorDetail("/note", "length_invalid")]);
        }

        if (!AuthoringText.Fits(composed, MaximumNoteCodePoints))
        {
            return Error.Invalid("note is at most 4000 characters", [new ErrorDetail("/note", "too_long")]);
        }

        note = composed;
        return null;
    }
}
