using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Policy.Domain;
using Evidgate.Modules.Policy.Infrastructure.Persistence;

namespace Evidgate.Modules.Policy.Application.Releases;

/// <summary>The applicable policy of a project: which evidence decides the release and, for manual evidence, its selector.</summary>
/// <param name="Id">The policy revision id the aggregate is stored under.</param>
/// <param name="Mode">One of <see cref="ReleaseEvidenceModes"/>.</param>
/// <param name="Selector">The required-case selector, or null when every case of the eligible revisions is required.</param>
/// <param name="SelectorHash">The canonical hash of the selector, or null when the policy names no selector.</param>
internal sealed record ReleaseEvidencePolicy(
    Guid Id,
    string Mode,
    ManualCaseSelector? Selector,
    string? SelectorHash)
{
    internal bool IsManual => Mode is ReleaseEvidenceModes.Manual or ReleaseEvidenceModes.Both;
}

/// <summary>
/// Reads one policy revision's release-evidence facts from the stored body. A policy body that names an unknown mode,
/// a malformed selector or an unknown priority fails closed: the caller may not silently downgrade a manual policy.
/// </summary>
internal static class ReleaseEvidencePolicyReader
{
    private static readonly JsonSerializerOptions HashOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private static readonly HashSet<string> Priorities = new(StringComparer.Ordinal)
    {
        "critical", "high", "medium", "low",
    };

    /// <summary>The project's active revision, or null when the project has no active policy revision.</summary>
    internal static async ValueTask<ReleaseEvidencePolicy?> ReadActiveAsync(
        ITenantDb db,
        Guid orgId,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<PolicyRow>(
            ReleaseDecisionSql.ActivePolicy,
            new { org_id = orgId, project_id = projectId },
            cancellationToken).ConfigureAwait(false);
        return row is null ? null : Parse(row);
    }

    /// <summary>One policy revision of the project, or null when the id is not visible in it.</summary>
    internal static async ValueTask<ReleaseEvidencePolicy?> ReadByIdAsync(
        ITenantDb db,
        Guid orgId,
        Guid projectId,
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<PolicyRow>(
            ReleaseDecisionSql.PolicyById,
            new { org_id = orgId, project_id = projectId, revision_id = revisionId },
            cancellationToken).ConfigureAwait(false);
        return row is null ? null : Parse(row);
    }

    /// <summary>The known mode, with an absent value defaulting to <c>automated</c>; an unknown value throws.</summary>
    internal static string NormalizeMode(string? mode) => mode switch
    {
        null or "" or ReleaseEvidenceModes.Automated => ReleaseEvidenceModes.Automated,
        ReleaseEvidenceModes.Manual => ReleaseEvidenceModes.Manual,
        ReleaseEvidenceModes.Both => ReleaseEvidenceModes.Both,
        _ => throw new InvalidOperationException($"the policy names an unknown release_evidence mode '{mode}'"),
    };

    private static ReleaseEvidencePolicy Parse(PolicyRow row)
    {
        var selector = ParseSelector(row.ManualRequired);
        return new ReleaseEvidencePolicy(row.Id, NormalizeMode(row.Mode), selector, SelectorHash(selector));
    }

    private static ManualCaseSelector? ParseSelector(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("the policy manual_required member is not an object");
        }

        var nodes = new List<Guid>();
        var requirements = new List<Guid>();
        string? minPriority = null;
        foreach (var member in root.EnumerateObject())
        {
            switch (member.Name)
            {
                case "feature_node_ids":
                    ParseIds(member.Value, nodes, "feature_node_ids");
                    break;
                case "requirement_ids":
                    ParseIds(member.Value, requirements, "requirement_ids");
                    break;
                case "min_priority":
                    minPriority = ParseMinPriority(member.Value);
                    break;
                default:
                    throw new InvalidOperationException($"the policy manual_required member names an unknown field '{member.Name}'");
            }
        }

        if (nodes.Count == 0 && requirements.Count == 0 && minPriority is null)
        {
            return null;
        }

        return new ManualCaseSelector(
            [.. nodes.Distinct().Order()],
            [.. requirements.Distinct().Order()],
            minPriority);
    }

    private static void ParseIds(JsonElement value, List<Guid> target, string name)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException($"the policy manual_required.{name} is not an array");
        }

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var id))
            {
                throw new InvalidOperationException($"the policy manual_required.{name} carries a non-UUID entry");
            }

            target.Add(id);
        }
    }

    private static string? ParseMinPriority(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String when Priorities.Contains(value.GetString()!) => value.GetString(),
        _ => throw new InvalidOperationException("the policy manual_required.min_priority is not a known priority"),
    };

    private static string? SelectorHash(ManualCaseSelector? selector) =>
        selector is null
            ? null
            : CanonicalHash.Compute(JsonSerializer.Serialize(selector, HashOptions));

    private sealed class PolicyRow
    {
        public Guid Id { get; set; }

        public string? Mode { get; set; }

        public string? ManualRequired { get; set; }
    }
}
