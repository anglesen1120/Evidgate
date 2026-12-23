using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Application.ManualRuns;

/// <summary>A validated create-run request, its texts already NFC and trimmed.</summary>
/// <param name="Name">1..200 code points.</param>
/// <param name="BuildLabel">1..128 code points.</param>
/// <param name="FeatureNodeId">The one selection member when the run takes a node and its subtree.</param>
/// <param name="RequirementIds">Distinct requirement ids, in the order the caller named them.</param>
/// <param name="CaseIds">Distinct case ids, in the order the caller named them.</param>
/// <param name="EnvironmentRevisionId">Optional environment revision of the project.</param>
/// <param name="ReleaseId">Optional release of the project.</param>
internal sealed record ManualRunRequest(
    string Name,
    string BuildLabel,
    Guid? FeatureNodeId,
    Guid[]? RequirementIds,
    Guid[]? CaseIds,
    Guid? EnvironmentRevisionId,
    Guid? ReleaseId);

/// <summary>Reads a create-run body member by member, so every mistake has its own 422 path.</summary>
internal static class ManualRunBody
{
    /// <summary>Code points of a run name (the column check's upper bound).</summary>
    internal const int MaximumNameCodePoints = 200;

    /// <summary>Code points of a build label (the column check's upper bound).</summary>
    internal const int MaximumBuildLabelCodePoints = 128;

    /// <summary>Requirement ids one selection may name.</summary>
    internal const int MaximumRequirementIds = 50;

    /// <summary>Case ids one selection may name.</summary>
    internal const int MaximumCaseIds = 500;

    /// <summary>The root members of <c>POST /v1/projects/{p}/manual-runs</c>.</summary>
    internal static readonly string[] WriteMembers =
        ["name", "build_label", "selection", "environment_revision_id", "release_id"];

    /// <summary>The members of the <c>selection</c> object.</summary>
    internal static readonly string[] SelectionMembers = ["feature_node_id", "requirement_ids", "case_ids"];

    /// <summary>Reads and validates a create-run body.</summary>
    /// <param name="body">The strict JSON object the route read.</param>
    internal static Result<ManualRunRequest> Read(JsonElement body)
    {
        if (Text(body, "name", MaximumNameCodePoints, out var name) is { } nameError)
        {
            return Result.Failure<ManualRunRequest>(nameError);
        }

        if (Text(body, "build_label", MaximumBuildLabelCodePoints, out var buildLabel) is { } labelError)
        {
            return Result.Failure<ManualRunRequest>(labelError);
        }

        var selection = Selection(body);
        if (!selection.IsSuccess)
        {
            return Result.Failure<ManualRunRequest>(selection.Error!);
        }

        if (OptionalGuid(body, "environment_revision_id", out var environmentRevisionId) is { } environmentError)
        {
            return Result.Failure<ManualRunRequest>(environmentError);
        }

        if (OptionalGuid(body, "release_id", out var releaseId) is { } releaseError)
        {
            return Result.Failure<ManualRunRequest>(releaseError);
        }

        var chosen = selection.Value;
        return Result.Success(new ManualRunRequest(
            name, buildLabel, chosen.FeatureNodeId, chosen.RequirementIds, chosen.CaseIds, environmentRevisionId, releaseId));
    }

    private static Error? Text(JsonElement body, string member, int maxCodePoints, out string value)
    {
        value = string.Empty;

        if (!body.TryGetProperty(member, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return AuthoringErrors.Invalid($"/{member}", "required", $"the {member} is required");
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            return AuthoringErrors.Invalid($"/{member}", "invalid_type", $"the {member} must be a string");
        }

        var raw = element.GetString()!;

        // Normalisation throws on an unpaired surrogate, so it is refused before NFC.
        if (!RequirementRules.IsStorable(raw))
        {
            return AuthoringErrors.Invalid($"/{member}", "invalid_text", $"the {member} holds a NUL or an unpaired surrogate");
        }

        var normalized = (AuthoringText.Normalize(raw) ?? string.Empty).Trim();
        if (normalized.Length == 0)
        {
            return AuthoringErrors.Invalid($"/{member}", "required", $"the {member} is required");
        }

        foreach (var rune in normalized.EnumerateRunes())
        {
            if (Rune.IsControl(rune))
            {
                return AuthoringErrors.Invalid($"/{member}", "invalid_text", $"the {member} holds a control character");
            }
        }

        if (!AuthoringText.Fits(normalized, maxCodePoints))
        {
            return AuthoringErrors.Invalid(
                $"/{member}",
                "too_long",
                $"the {member} must be at most {maxCodePoints} characters");
        }

        value = normalized;
        return null;
    }

    private static Error? OptionalGuid(JsonElement body, string member, out Guid? value)
    {
        value = null;
        if (!body.TryGetProperty(member, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String || !Guid.TryParse(element.GetString(), out var id))
        {
            return AuthoringErrors.Invalid($"/{member}", "invalid_value", $"the {member} must be a uuid");
        }

        value = id;
        return null;
    }

    private static Result<ManualRunSelection> Selection(JsonElement body)
    {
        if (!body.TryGetProperty("selection", out var selection) || selection.ValueKind == JsonValueKind.Null)
        {
            return Result.Failure<ManualRunSelection>(AuthoringErrors.Invalid(
                "/selection", "required", "the selection is required"));
        }

        if (selection.ValueKind != JsonValueKind.Object)
        {
            return Result.Failure<ManualRunSelection>(AuthoringErrors.Invalid(
                "/selection", "invalid_type", "the selection must be a JSON object"));
        }

        foreach (var property in selection.EnumerateObject())
        {
            if (!SelectionMembers.Contains(property.Name, StringComparer.Ordinal))
            {
                return Result.Failure<ManualRunSelection>(AuthoringErrors.Invalid(
                    "/selection/" + AuthoringText.Brief(property.Name),
                    "unknown_field",
                    "the selection has a member this route does not accept"));
            }
        }

        var hasNode = selection.TryGetProperty("feature_node_id", out var nodeElement) && nodeElement.ValueKind != JsonValueKind.Null;
        var hasRequirements = selection.TryGetProperty("requirement_ids", out var requirementsElement) && requirementsElement.ValueKind != JsonValueKind.Null;
        var hasCases = selection.TryGetProperty("case_ids", out var casesElement) && casesElement.ValueKind != JsonValueKind.Null;

        if ((hasNode ? 1 : 0) + (hasRequirements ? 1 : 0) + (hasCases ? 1 : 0) != 1)
        {
            return Result.Failure<ManualRunSelection>(AuthoringErrors.Invalid(
                "/selection",
                "one_required",
                "the selection must name exactly one of feature_node_id, requirement_ids or case_ids"));
        }

        if (hasNode)
        {
            if (nodeElement.ValueKind != JsonValueKind.String || !Guid.TryParse(nodeElement.GetString(), out var nodeId))
            {
                return Result.Failure<ManualRunSelection>(AuthoringErrors.Invalid(
                    "/selection/feature_node_id", "invalid_value", "the feature_node_id must be a uuid"));
            }

            return Result.Success(new ManualRunSelection(nodeId, null, null));
        }

        if (hasRequirements)
        {
            return Ids(requirementsElement, "requirement_ids", MaximumRequirementIds, out var requirementIds) is { } error
                ? Result.Failure<ManualRunSelection>(error)
                : Result.Success(new ManualRunSelection(null, requirementIds, null));
        }

        return Ids(casesElement, "case_ids", MaximumCaseIds, out var caseIds) is { } casesError
            ? Result.Failure<ManualRunSelection>(casesError)
            : Result.Success(new ManualRunSelection(null, null, caseIds));
    }

    private static Error? Ids(JsonElement array, string member, int maximum, out Guid[] ids)
    {
        ids = [];

        if (array.ValueKind != JsonValueKind.Array)
        {
            return AuthoringErrors.Invalid($"/selection/{member}", "invalid_type", $"the {member} must be an array of uuids");
        }

        var seen = new HashSet<Guid>();
        var list = new List<Guid>(Math.Min(array.GetArrayLength(), maximum));
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var id))
            {
                return AuthoringErrors.Invalid($"/selection/{member}", "invalid_value", $"the {member} must hold uuids");
            }

            if (seen.Add(id))
            {
                list.Add(id);
            }
        }

        if (list.Count < 1 || list.Count > maximum)
        {
            return AuthoringErrors.Invalid(
                $"/selection/{member}",
                "out_of_range",
                $"the {member} must name between 1 and {maximum} distinct ids");
        }

        ids = [.. list];
        return null;
    }

    /// <summary>The one selection member that was named.</summary>
    /// <param name="FeatureNodeId">The node, or null.</param>
    /// <param name="RequirementIds">The distinct requirement ids, or null.</param>
    /// <param name="CaseIds">The distinct case ids, or null.</param>
    private sealed record ManualRunSelection(Guid? FeatureNodeId, Guid[]? RequirementIds, Guid[]? CaseIds);
}
