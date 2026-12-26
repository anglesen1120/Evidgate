using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;

namespace Evidgate.Modules.Authoring.Endpoints;

/// <summary>The body of the generation create and estimate routes, read once into the command; shape errors travel on
/// the command so the handler answers them after the project scope checks.</summary>
internal static class AuthoringGenerationPayload
{
    /// <summary>The create body cap: 64 KiB.</summary>
    internal const int BodyCap = 64 * 1024;

    private static readonly string[] Members =
    [
        "action", "intake_id", "checklist_item_ids", "manual_case_ids", "feature_node_id",
        "target_language", "confirm_edited", "role_profile_ref", "run_note", "requirement_ids", "bug_id",
        "release_id", "run_id", "evidence_revision",
    ];

    private static readonly string[] ProfileRefMembers = ["profile_id", "version_no", "source"];

    /// <summary>Reads the body into a command; every shape problem is carried as <c>RequestError</c>.</summary>
    /// <param name="projectId">The project from the route.</param>
    /// <param name="body">The parsed body, or <c>Undefined</c> when the reader already failed.</param>
    /// <param name="readError">The reader's error, if any.</param>
    /// <param name="idempotencyKey">The raw header.</param>
    internal static StartGenerationCommand Read(
        Guid projectId,
        JsonElement body,
        Error? readError,
        string idempotencyKey)
    {
        if (readError is not null)
        {
            return Shape(projectId, idempotencyKey, readError);
        }

        if (AuthoringEndpointSupport.UnknownMembers(body, Members, "generation request") is { } unknown)
        {
            return Shape(projectId, idempotencyKey, unknown);
        }

        Guid? intakeId = null;
        Guid? featureNodeId = null;
        string? targetLanguage = null;
        string? runNote = null;
        IReadOnlyList<Guid>? checklistItemIds = null;
        IReadOnlyList<Guid>? manualCaseIds = null;
        bool? confirmEdited = null;
        Guid? profileId = null;
        int? profileVersionNo = null;
        string? profileSource = null;
        IReadOnlyList<Guid>? requirementIds = null;
        Guid? bugId = null;
        var error = ReadString(body, "action", out var action)
            ?? ReadGuid(body, "intake_id", out intakeId)
            ?? ReadGuid(body, "feature_node_id", out featureNodeId)
            ?? ReadString(body, "target_language", out targetLanguage)
            ?? ReadString(body, "run_note", out runNote)
            ?? ReadGuidArray(body, "checklist_item_ids", out checklistItemIds)
            ?? ReadGuidArray(body, "manual_case_ids", out manualCaseIds)
            ?? ReadBool(body, "confirm_edited", out confirmEdited)
            ?? ReadGuidArray(body, "requirement_ids", out requirementIds)
            ?? ReadGuid(body, "bug_id", out bugId)
            ?? ReadProfileRef(body, out profileId, out profileVersionNo, out profileSource);
        if (error is not null)
        {
            return Shape(projectId, idempotencyKey, error);
        }

        var (command, resultError) = WithResultMembers(body, new StartGenerationCommand(
            projectId,
            action,
            intakeId,
            featureNodeId,
            profileId,
            profileVersionNo,
            runNote,
            idempotencyKey,
            profileSource,
            ChecklistItemIds: checklistItemIds,
            ManualCaseIds: manualCaseIds,
            TargetLanguage: targetLanguage,
            ConfirmEdited: confirmEdited,
            RequirementIds: requirementIds,
            BugId: bugId));

        return (resultError ?? OtherActionMember(command)) is { } unsupported
            ? Shape(projectId, idempotencyKey, unsupported)
            : command;
    }

    // The members only the result text actions read.
    private static (StartGenerationCommand Command, Error? Error) WithResultMembers(
        JsonElement body,
        StartGenerationCommand command)
    {
        Guid? releaseId = null;
        Guid? runId = null;
        int? evidenceRevision = null;
        var error = ReadGuid(body, "release_id", out releaseId)
            ?? ReadGuid(body, "run_id", out runId)
            ?? ReadInt(body, "evidence_revision", out evidenceRevision);

        return (command with { ReleaseId = releaseId, RunId = runId, EvidenceRevision = evidenceRevision }, error);
    }

    // A served action refuses the members it does not read; an unknown action is answered by the handler.
    private static Error? OtherActionMember(StartGenerationCommand command)
    {
        var action = command.Action;
        if (!GenerationActionSpec.IsServed(action))
        {
            return null;
        }

        // A mixed source wins over every per-action rule.
        if (command.BugId is not null && command.RequirementIds is not null)
        {
            return GenerationErrors.Invalid("/bug_id", "mixed_sources", "a run reads requirements or a bug, not both");
        }

        var targeted = action is GenerationActionSpec.RebuildAction or GenerationActionSpec.TranslateAction;
        var results = GenerationActionSpec.IsResultTextKind(action);
        (string Path, bool Sent, bool Read)[] members =
        [
            ("/intake_id", command.IntakeId is not null, action is GenerationActionSpec.ChecklistAction),
            ("/feature_node_id", command.FeatureNodeId is not null, !results),
            ("/checklist_item_ids", command.ChecklistItemIds is not null,
                !results && action is not GenerationActionSpec.ChecklistAction),
            ("/manual_case_ids", command.ManualCaseIds is not null, targeted),
            ("/release_id", command.ReleaseId is not null, action is GenerationActionSpec.ReleaseSummaryAction),
            ("/run_id", command.RunId is not null, action is GenerationActionSpec.FailureTriageAction),
            ("/evidence_revision", command.EvidenceRevision is not null, action is GenerationActionSpec.FailureTriageAction),
            ("/target_language", command.TargetLanguage is not null, results || action is GenerationActionSpec.TranslateAction),
            ("/confirm_edited", command.ConfirmEdited is not null, action is GenerationActionSpec.RebuildAction),
            ("/requirement_ids", command.RequirementIds is not null, action is GenerationActionSpec.ChecklistAction),
            ("/bug_id", command.BugId is not null, action is GenerationActionSpec.TestCaseAction),
        ];
        foreach (var (path, sent, read) in members)
        {
            if (sent && !read)
            {
                return GenerationErrors.Invalid(path, "not_supported", $"{path[1..]} is not an input of the {action} action");
            }
        }

        return null;
    }

    private static StartGenerationCommand Shape(Guid projectId, string key, Error error) =>
        new(projectId, null, null, null, null, null, null, key, RequestError: error);

    private static Error? ReadString(JsonElement root, string name, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            return GenerationErrors.Invalid("/" + name, "invalid_type", $"\"{name}\" must be a string");
        }

        value = element.GetString();
        return null;
    }

    private static Error? ReadBool(JsonElement root, string name, out bool? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return GenerationErrors.Invalid("/" + name, "invalid_type", $"\"{name}\" must be a boolean");
        }

        value = element.GetBoolean();
        return null;
    }

    private static Error? ReadGuid(JsonElement root, string name, out Guid? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String || !Guid.TryParse(element.GetString(), out var parsed))
        {
            return GenerationErrors.Invalid("/" + name, "invalid", $"\"{name}\" must be a uuid");
        }

        value = parsed;
        return null;
    }

    private static Error? ReadInt(JsonElement root, string name, out int? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var number) || number < 1)
        {
            return GenerationErrors.Invalid("/" + name, "invalid", $"\"{name}\" must be a positive integer");
        }

        value = number;
        return null;
    }

    private static Error? ReadGuidArray(JsonElement root, string name, out IReadOnlyList<Guid>? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            return GenerationErrors.Invalid("/" + name, "invalid_type", $"\"{name}\" must be an array of uuids");
        }

        var list = new List<Guid>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var id))
            {
                return GenerationErrors.Invalid("/" + name, "invalid", $"\"{name}\" must be an array of uuids");
            }

            list.Add(id);
        }

        value = list;
        return null;
    }

    private static Error? ReadProfileRef(JsonElement body, out Guid? profileId, out int? versionNo, out string? source)
    {
        profileId = null;
        versionNo = null;
        source = null;
        if (!body.TryGetProperty("role_profile_ref", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return GenerationErrors.Invalid("/role_profile_ref", "invalid_type", "role_profile_ref must be an object");
        }

        if (AuthoringEndpointSupport.UnknownMembers(element, ProfileRefMembers, "role profile reference", "/role_profile_ref/") is { } unknown)
        {
            return unknown;
        }

        if (ReadGuid(element, "profile_id", out var id) is { } idError)
        {
            return Rebase(idError, "/role_profile_ref/profile_id");
        }

        profileId = id;
        if (element.TryGetProperty("version_no", out var version) && version.ValueKind != JsonValueKind.Null)
        {
            if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number < 1)
            {
                return GenerationErrors.Invalid("/role_profile_ref/version_no", "invalid", "version_no must be a positive integer");
            }

            versionNo = number;
        }

        if (ReadString(element, "source", out var sourceValue) is { } sourceError)
        {
            return Rebase(sourceError, "/role_profile_ref/source");
        }

        source = sourceValue;
        // A sent reference names a profile; an empty one must not fall back to the platform default.
        return profileId is null || string.IsNullOrWhiteSpace(source)
            ? GenerationErrors.Invalid("/role_profile_ref", "required", "a role profile reference needs an id and a source")
            : null;
    }

    private static Error Rebase(Error error, string path) =>
        GenerationErrors.Invalid(path, error.Details is { Count: > 0 } details ? details[0].Reason : "invalid", error.Message);
}
