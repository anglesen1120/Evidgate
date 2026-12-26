using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>
/// Accept the drafts one succeeded generation produced (<c>POST …/authoring/generations/{g}/accept</c>): each chosen
/// draft moves out of <c>draft</c> in one batch (an item to <c>active</c>, a test case to <c>approved</c>), and the
/// generation records what it published.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="GenerationId">The generation from the route.</param>
/// <param name="ExpectedVersion">The generation row version the caller's <c>If-Match</c> names.</param>
/// <param name="Body">The parsed request body: <c>{refs: [{entity_kind, entity_id, version_no}], reason?}</c>.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record AcceptGenerationCommand(
    Guid ProjectId,
    Guid GenerationId,
    int ExpectedVersion,
    JsonElement Body,
    string IdempotencyKey)
    : ICommand<Result<AcceptGenerationResponse>>, IIdempotentCommand;

/// <summary>One draft version an accept published.</summary>
/// <param name="EntityKind">The entity kind, <c>checklist_item</c> or <c>manual_test_case</c>.</param>
/// <param name="EntityId">The entity the version belongs to.</param>
/// <param name="VersionId">The published <c>authoring_version.id</c>.</param>
/// <param name="VersionNo">The version number the publication produced.</param>
internal sealed record GenerationAcceptedRef(string EntityKind, Guid EntityId, Guid VersionId, int VersionNo);

/// <summary>The <c>200</c> answer of the accept route.</summary>
/// <param name="Accepted">The published versions of every requested reference, in request order.</param>
/// <param name="Changed">False when every requested reference was already accepted, so nothing was written.</param>
/// <param name="LinksWritten">Requirement and bug links this call wrote; absent when the run has no such source.</param>
/// <param name="LinksSkipped">Links the run named that were not written: the source is gone or the link existed.</param>
internal sealed record AcceptGenerationResponse(
    IReadOnlyList<GenerationAcceptedRef> Accepted,
    bool Changed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? LinksWritten = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? LinksSkipped = null);

/// <summary>One reference of the accept body.</summary>
/// <param name="EntityKind">The entity kind the caller names.</param>
/// <param name="EntityId">The draft's entity id.</param>
/// <param name="VersionNo">The draft version the caller last read.</param>
internal sealed record AcceptGenerationRef(string EntityKind, Guid EntityId, int VersionNo);

/// <summary>The accept body after validation.</summary>
/// <param name="Refs">The non-empty, duplicate-free references.</param>
/// <param name="Reason">The optional 1..500 character reason stored on the published version rows.</param>
internal sealed record AcceptGenerationRequest(IReadOnlyList<AcceptGenerationRef> Refs, string? Reason);

/// <summary>Reads the accept body and answers its shape refusals at the member the caller sent.</summary>
internal static class AcceptGenerationRequestReader
{
    /// <summary>
    /// The most drafts one generation can hold: the output schemas' <c>maxItems</c>. A larger reference list cannot
    /// name anything the generation produced.
    /// </summary>
    internal const int MaxRefs = 100;

    /// <summary>The reason bound of the <c>authoring_version.reason</c> column.</summary>
    internal const int MaxReasonLength = 500;

    /// <summary>Reads the body, answering the 422 of a shape problem.</summary>
    /// <param name="body">The parsed request body.</param>
    /// <returns>The validated request, or the 422.</returns>
    internal static (AcceptGenerationRequest? Request, Error? Error) Read(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            return (null, AuthoringErrors.Invalid("/refs", "required", "the accept body names the drafts to publish"));
        }

        var problems = new List<ErrorDetail>();
        var refs = ReadRefs(body, problems);
        var reason = ReadReason(body, problems);

        if (problems.Count > 0 || refs is null)
        {
            return (null, AuthoringErrors.InvalidMany("the generation accept body is not valid", problems));
        }

        return (new AcceptGenerationRequest(refs, reason), null);
    }

    private static List<AcceptGenerationRef>? ReadRefs(JsonElement body, List<ErrorDetail> problems)
    {
        if (!body.TryGetProperty("refs", out var value) || value.ValueKind != JsonValueKind.Array)
        {
            problems.Add(new ErrorDetail("/refs", "required"));
            return null;
        }

        var count = value.GetArrayLength();
        if (count == 0 || count > MaxRefs)
        {
            problems.Add(new ErrorDetail("/refs", "length_invalid"));
            return null;
        }

        var refs = new List<AcceptGenerationRef>(count);
        var seen = new HashSet<(string Kind, Guid Id)>();
        var index = 0;
        foreach (var element in value.EnumerateArray())
        {
            ReadRef(element, index, seen, problems, refs);
            index++;
        }

        return problems.Count > 0 ? null : refs;
    }

    private static void ReadRef(
        JsonElement element,
        int index,
        HashSet<(string Kind, Guid Id)> seen,
        List<ErrorDetail> problems,
        List<AcceptGenerationRef> refs)
    {
        var path = "/refs/" + index.ToString(CultureInfo.InvariantCulture);
        if (element.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new ErrorDetail(path, "object_required"));
            return;
        }

        var kind = element.TryGetProperty("entity_kind", out var kindElement) && kindElement.ValueKind == JsonValueKind.String
            ? kindElement.GetString()
            : null;
        if (!string.Equals(kind, AuthoringWireValues.EntityKindName(AuthoringEntityKind.ChecklistItem), StringComparison.Ordinal)
            && !string.Equals(kind, AuthoringWireValues.EntityKindName(AuthoringEntityKind.ManualTestCase), StringComparison.Ordinal))
        {
            problems.Add(new ErrorDetail(path + "/entity_kind", "invalid"));
        }

        var id = ReadUuid(element, "entity_id", path, problems);
        var versionNo = ReadVersionNo(element, path, problems);

        if (kind is null || id is null || versionNo is null)
        {
            return;
        }

        if (!seen.Add((kind, id.Value)))
        {
            problems.Add(new ErrorDetail(path + "/entity_id", "duplicate"));
            return;
        }

        refs.Add(new AcceptGenerationRef(kind, id.Value, versionNo.Value));
    }

    private static Guid? ReadUuid(JsonElement element, string member, string path, List<ErrorDetail> problems)
    {
        if (!element.TryGetProperty(member, out var value) || value.ValueKind != JsonValueKind.String
            || !Guid.TryParse(value.GetString(), out var id) || id == Guid.Empty)
        {
            problems.Add(new ErrorDetail(path + "/" + member, "invalid"));
            return null;
        }

        return id;
    }

    private static int? ReadVersionNo(JsonElement element, string path, List<ErrorDetail> problems)
    {
        if (!element.TryGetProperty("version_no", out var value) || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var versionNo) || versionNo < 1)
        {
            problems.Add(new ErrorDetail(path + "/version_no", "invalid"));
            return null;
        }

        return versionNo;
    }

    private static string? ReadReason(JsonElement body, List<ErrorDetail> problems)
    {
        if (!body.TryGetProperty("reason", out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            problems.Add(new ErrorDetail("/reason", "string_or_null_required"));
            return null;
        }

        var reason = AuthoringText.Normalize(value.GetString()!);
        if (string.IsNullOrWhiteSpace(reason) || AuthoringText.CodePointLength(reason) > MaxReasonLength)
        {
            problems.Add(new ErrorDetail("/reason", "length_invalid"));
            return null;
        }

        return reason;
    }
}

/// <summary>The accept route's refusals, in the shared API vocabulary.</summary>
internal static class AcceptGenerationErrors
{
    /// <summary>404 <c>not_found</c>: the generation is gone or belongs to another project.</summary>
    internal static Error NotFound() => Error.NotFound("no generation with that id is visible in this project");

    /// <summary>409 <c>invalid_transition</c>: only a succeeded generation is accepted.</summary>
    internal static Error NotSucceeded(string state) => AuthoringErrors.InvalidTransition(
        $"a generation in state {state} cannot be accepted");

    /// <summary>409 <c>invalid_transition</c>: a named draft is discarded, retired, deleted or already active.</summary>
    internal static Error DraftNotPublishable(int index) => Error.Conflict(
        ApiErrorCode.InvalidTransition,
        "a named draft cannot be published because it is no longer a draft",
        [new ErrorDetail("/refs/" + index.ToString(CultureInfo.InvariantCulture) + "/entity_id", "not_a_draft")]);

    /// <summary>422 <c>request_invalid</c>: a release summary or failure triage is text and produced no draft.</summary>
    internal static Error ResultText() => AuthoringErrors.Invalid(
        "/refs",
        "not_supported",
        "a release summary or failure triage has no drafts to accept");

    /// <summary>422 <c>request_invalid</c>: a reference names an entity this generation did not produce.</summary>
    internal static Error ForeignRef(int index) => AuthoringErrors.Invalid(
        "/refs/" + index.ToString(CultureInfo.InvariantCulture) + "/entity_id",
        "not_in_generation",
        "a reference names an entity this generation did not produce");

    /// <summary>
    /// 412 <c>precondition_failed</c>: one or more named drafts moved since they were read. The current generation
    /// version travels at <c>/version</c> and each stale draft's current version at <c>/refs/{i}/current_version_no</c>.
    /// </summary>
    /// <param name="generationVersion">The generation row version now.</param>
    /// <param name="stale">The stale references with their current versions.</param>
    internal static Error StaleDrafts(int generationVersion, IReadOnlyList<(int Index, int CurrentVersion)> stale)
    {
        ArgumentNullException.ThrowIfNull(stale);

        var details = new List<ErrorDetail>
        {
            new("/If-Match", "stale"),
            new("/version", generationVersion.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var (index, currentVersion) in stale)
        {
            var path = "/refs/" + index.ToString(CultureInfo.InvariantCulture) + "/version_no";
            details.Add(new ErrorDetail(path, "stale"));
            details.Add(new ErrorDetail(
                "/refs/" + index.ToString(CultureInfo.InvariantCulture) + "/current_version_no",
                currentVersion.ToString(CultureInfo.InvariantCulture)));
        }

        return new Error(
            ApiErrorCode.PreconditionFailed,
            "one or more drafts changed since they were read",
            412,
            Retryable: false,
            Details: details);
    }
}
