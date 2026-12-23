using System.Globalization;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Application.Commands;

/// <summary>
/// The request-level validation of the role profile writes: the content document, its source alternative and
/// the optional reason, with the frozen reason tokens and JSON pointers.
/// </summary>
internal static class RoleProfileValidation
{
    /// <summary>The audit metadata outcome of a created profile or appended version.</summary>
    internal const string OutcomeCreated = "created";

    /// <summary>The audit metadata outcome of a save that appended a new version.</summary>
    internal const string OutcomeUpdated = "updated";

    /// <summary>The 422 of a seed template id and version the catalogue does not carry.</summary>
    internal static Error UnknownSeed => Error.Invalid(
        "the seed template is not one this platform publishes",
        [new ErrorDetail("/clone_seed", "not_allowed_value")]);

    /// <summary>The 422 of a create that would exceed the project or tenant profile ceiling.</summary>
    /// <param name="path"><c>/content</c> or <c>/clone_seed</c>, naming the source the caller used.</param>
    internal static Error ProfileQuotaExceeded(string path) => Error.Invalid(
        "this project or organization has reached its custom role profile limit",
        [new ErrorDetail(path, "profile_quota_exceeded")]);

    /// <summary>
    /// The 412 of a head the caller did not read, carrying the current version so a retry needs no GET.
    /// </summary>
    /// <param name="currentVersion">The head's version.</param>
    internal static Error Stale(int currentVersion) => new(
        ApiErrorCode.PreconditionFailed,
        "the role profile changed since it was read; reload the current version and retry",
        412,
        Retryable: false,
        Details: [new ErrorDetail("version", currentVersion.ToString(CultureInfo.InvariantCulture))]);

    /// <summary>
    /// Reads and validates a create request: exactly one of content or clone seed, then the optional reason.
    /// </summary>
    /// <param name="command">The create request.</param>
    internal static (RoleProfileDocument? Document, string? Reason, bool Cloning, Error? Refusal) ReadCreate(
        CreateRoleProfileCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        var details = new Details();
        var hasContent = command.Content is { ValueKind: not (System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined) };
        var hasClone = command.CloneSeedId is not null || command.CloneSeedVersion is not null;
        RoleProfileDocument? document = null;

        if (hasContent && hasClone)
        {
            details.Add("/content", "invalid");
        }
        else if (!hasContent && !hasClone)
        {
            details.Add("/content", "required");
        }
        else if (hasContent)
        {
            var (parsed, parseDetails) = RoleProfileDocument.Parse(command.Content!.Value, "/content");
            document = parsed;
            details.AddRange(parseDetails);
            if (parsed is not null)
            {
                RefuseModelText(parsed, details);
            }
        }
        else
        {
            ReadCloneShape(command, details);
        }

        var reason = ReadReason(command.Reason, details);
        var refusal = Refuse(details);

        return refusal is null ? (document, reason, hasClone && !hasContent, null) : (null, null, false, refusal);
    }

    /// <summary>Reads and validates a save request: the content document and the optional reason.</summary>
    /// <param name="command">The save request.</param>
    internal static (RoleProfileDocument? Document, string? Reason, Error? Refusal) ReadSave(
        SaveRoleProfileCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        var details = new Details();
        var (document, parseDetails) = RoleProfileDocument.Parse(command.Content, "/content");
        details.AddRange(parseDetails);
        if (document is not null)
        {
            RefuseModelText(document, details);
        }

        var reason = ReadReason(command.Reason, details);
        var refusal = Refuse(details);

        return refusal is null ? (document, reason, null) : (null, null, refusal);
    }

    /// <summary>
    /// The audit detail of one successful role profile change: ids, version, outcome, seed copy and the
    /// before/after digests, never any profile text or the reason.
    /// </summary>
    /// <param name="profileId">The profile the outcome names.</param>
    /// <param name="projectId">The project the profile belongs to.</param>
    /// <param name="beforeHash">The head digest before the write, or null for a create.</param>
    /// <param name="afterHash">The digest of the accepted version.</param>
    /// <param name="outcome"><see cref="OutcomeCreated"/> or <see cref="OutcomeUpdated"/>.</param>
    /// <param name="versionNo">The version the outcome answers.</param>
    /// <param name="seed">The seed copy metadata, or null.</param>
    internal static AuditObject AuditObject(
        Guid profileId,
        Guid projectId,
        string? beforeHash,
        string? afterHash,
        string outcome,
        int versionNo,
        RoleProfileSeed? seed)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["outcome"] = outcome,
            ["version_no"] = versionNo.ToString(CultureInfo.InvariantCulture),
        };

        if (seed is not null)
        {
            metadata["seed_code"] = seed.Code;
            metadata["seed_version"] = seed.Version.ToString(CultureInfo.InvariantCulture);
        }

        return new AuditObject(
            "role_profile",
            profileId.ToString("D"),
            BeforeHash: HashBytes(beforeHash),
            AfterHash: HashBytes(afterHash),
            Metadata: metadata,
            ProjectId: projectId);
    }

    private static void ReadCloneShape(CreateRoleProfileCommand command, Details details)
    {
        if (command.CloneSeedId is null)
        {
            details.Add("/clone_seed/id", "required");
        }

        if (command.CloneSeedVersion is null)
        {
            details.Add("/clone_seed/seed_version", "required");
        }
        else if (command.CloneSeedVersion < 1)
        {
            details.Add("/clone_seed/seed_version", "invalid");
        }
    }

    private static string? ReadReason(string? reason, Details details)
    {
        if (reason is null)
        {
            return null;
        }

        var prepared = RoleProfileText.Prepare(reason);
        var count = RoleProfileText.CountCodePoints(prepared);

        if (count == 0)
        {
            details.Add("/reason", "required");
        }
        else if (count > RoleProfileText.MaxReasonLength)
        {
            details.Add("/reason", "too_long");
        }
        else if (!RoleProfileText.IsClean(prepared, allowLineBreaks: true))
        {
            details.Add("/reason", "invalid_text");
        }
        else if (SecretShape.ModelTextLooksSecret(prepared))
        {
            details.Add("/reason", "secret_value_detected");
        }
        else
        {
            return prepared;
        }

        return null;
    }

    // The saved text reaches a model, so it carries the model-text rule as well as the prose scan Parse already ran.
    private static void RefuseModelText(RoleProfileDocument document, Details details)
    {
        if (SecretShape.ModelTextLooksSecret(document.Name))
        {
            details.Add("/content/name", "secret_value_detected");
        }

        if (SecretShape.ModelTextLooksSecret(document.Description))
        {
            details.Add("/content/description", "secret_value_detected");
        }

        if (SecretShape.ModelTextLooksSecret(document.StyleInstructions))
        {
            details.Add("/content/style_instructions", "secret_value_detected");
        }
    }

    private static Error? Refuse(Details details)
    {
        if (details.Count == 0)
        {
            return null;
        }

        var list = details.ToList();
        RecordRefusals(list);

        return Error.Invalid("the role profile request is not valid", list);
    }

    private static void RecordRefusals(IReadOnlyList<ErrorDetail> details)
    {
        foreach (var detail in details)
        {
            var field = detail.Path switch
            {
                "/content/name" => "name",
                "/content/description" => "description",
                "/content/style_instructions" => "style_instructions",
                "/reason" => "reason",
                _ => null,
            };

            if (field is not null && detail.Reason is "too_long" or "invalid_text" or "secret_value_detected")
            {
                EvidgateTelemetry.RecordRoleTextRefused(field, detail.Reason);
            }
        }
    }

    private static byte[]? HashBytes(string? contentHash) =>
        contentHash is null ? null : Convert.FromHexString(contentHash[CanonicalHash.Prefix.Length..]);

    /// <summary>The ordered, bounded collector that merges the document's details with the request's.</summary>
    private sealed class Details
    {
        private readonly List<ErrorDetail> _details = [];

        internal int Count => _details.Count;

        internal void Add(string path, string reason)
        {
            if (_details.Count < RoleProfileDocument.MaxDetails)
            {
                _details.Add(new ErrorDetail(path, reason));
            }
        }

        internal void AddRange(IReadOnlyList<ErrorDetail> details)
        {
            foreach (var detail in details)
            {
                Add(detail.Path, detail.Reason);
            }
        }

        internal List<ErrorDetail> ToList() => _details;
    }
}
