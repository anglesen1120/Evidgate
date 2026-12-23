using System.Globalization;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

internal sealed partial class GenerationSourceReader
{
    /// <summary>A checklist run over the head versions of the named requirements, beside or instead of an intake.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="intakeId">The intake, or null for a requirement-only run.</param>
    /// <param name="requirementIds">The requirement ids in request order.</param>
    /// <param name="requestedNodeId">The node the caller named, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<(GenerationSource? Source, Error? Error)> ChecklistWithRequirementsAsync(
        Guid orgId,
        Guid projectId,
        Guid? intakeId,
        IReadOnlyList<Guid> requirementIds,
        Guid? requestedNodeId,
        CancellationToken cancellationToken)
    {
        var (intake, intakeError) = await ReadIntakeAsync(orgId, projectId, intakeId, cancellationToken).ConfigureAwait(false);
        if (intakeError is not null)
        {
            return (null, intakeError);
        }

        var (nodeId, nodeTitle, nodeError) = await ResolveNodeAsync(
            orgId, projectId, intake?.FeatureNodeId, requestedNodeId, cancellationToken).ConfigureAwait(false);
        if (nodeError is not null)
        {
            return (null, nodeError);
        }

        var rows = (await db.QueryAsync<AuthoringGenerationSourceSql.RequirementRow>(
            AuthoringGenerationSourceSql.RequirementHeads,
            new { org_id = orgId, project_id = projectId, ids = requirementIds.ToArray() },
            cancellationToken).ConfigureAwait(false)).ToDictionary(row => row.RequirementId);

        var entries = new List<RequirementEntry>(requirementIds.Count);
        for (var index = 0; index < requirementIds.Count; index++)
        {
            if (!rows.TryGetValue(requirementIds[index], out var row))
            {
                return Refused(
                    string.Create(CultureInfo.InvariantCulture, $"/requirement_ids/{index}"),
                    "requirement_not_found",
                    RequirementNotFoundMessage);
            }

            entries.Add(new RequirementEntry(row.RequirementId, row.VersionId, RequirementText(row)));
        }

        return BuildChecklist(intakeId, intake, nodeId, nodeTitle, entries);
    }

    /// <summary>The pinned versions of a queued requirement run, read by version id, never from the head.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="intakeId">The intake, or null for a requirement-only run.</param>
    /// <param name="versionIds">The pinned version ids in label order.</param>
    /// <param name="requestedNodeId">The node named on the row, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<(GenerationSource? Source, Error? Error)> ChecklistFromPinsAsync(
        Guid orgId,
        Guid projectId,
        Guid? intakeId,
        IReadOnlyList<Guid> versionIds,
        Guid? requestedNodeId,
        CancellationToken cancellationToken)
    {
        var (intake, intakeError) = await ReadIntakeAsync(orgId, projectId, intakeId, cancellationToken).ConfigureAwait(false);
        if (intakeError is not null)
        {
            return (null, intakeError);
        }

        var (nodeId, nodeTitle, nodeError) = await ResolveNodeAsync(
            orgId, projectId, intake?.FeatureNodeId, requestedNodeId, cancellationToken).ConfigureAwait(false);
        if (nodeError is not null)
        {
            return (null, nodeError);
        }

        var rows = (await db.QueryAsync<AuthoringGenerationSourceSql.RequirementRow>(
            AuthoringGenerationSourceSql.RequirementPins,
            new { org_id = orgId, project_id = projectId, ids = versionIds.ToArray() },
            cancellationToken).ConfigureAwait(false)).ToDictionary(row => row.VersionId);

        var entries = new List<RequirementEntry>(versionIds.Count);
        for (var index = 0; index < versionIds.Count; index++)
        {
            if (!rows.TryGetValue(versionIds[index], out var row))
            {
                return Refused(
                    string.Create(CultureInfo.InvariantCulture, $"/requirement_ids/{index}"),
                    "requirement_not_found",
                    RequirementNotFoundMessage);
            }

            entries.Add(new RequirementEntry(row.RequirementId, row.VersionId, RequirementText(row)));
        }

        return BuildChecklist(intakeId, intake, nodeId, nodeTitle, entries);
    }

    // Label order is the ordinal order of the record text, ties by requirement id, so equal content always labels alike.
    private static (GenerationSource? Source, Error? Error) BuildChecklist(
        Guid? intakeId,
        AuthoringGenerationSql.StartIntakeRow? intake,
        Guid nodeId,
        string nodeTitle,
        IReadOnlyList<RequirementEntry> entries)
    {
        var ordered = entries
            .OrderBy(entry => entry.Text, StringComparer.Ordinal)
            .ThenBy(entry => entry.RequirementId)
            .ToArray();

        var records = new List<AuthoringLlmInput>(ordered.Length + (intake is null ? 0 : 1));
        var codePoints = 0;
        if (intake is not null)
        {
            records.Add(new AuthoringLlmInput("intake:" + Id(intakeId!.Value), intake.Text!));
            codePoints += GenerationEnvelopeBuilder.CountCodePoints(intake.Text!);
        }

        var identity = new JsonArray();
        var versionIds = new JsonArray();
        for (var index = 0; index < ordered.Length; index++)
        {
            var record = new AuthoringLlmInput(
                "requirement:" + GenerationRequirementLabels.Label(index), ordered[index].Text);
            records.Add(record);
            identity.Add(new JsonObject { ["source_id"] = record.SourceId, ["text"] = record.Text });
            versionIds.Add(Id(ordered[index].VersionId));
            codePoints += GenerationEnvelopeBuilder.CountCodePoints(record.Text);
        }

        var inputHashParts = new JsonObject
        {
            ["feature_node_id"] = Id(nodeId),
            ["node_title_hash"] = CanonicalHash.Compute(JsonValue.Create(nodeTitle).ToJsonString()),
            ["requirements_hash"] = CanonicalHash.Compute(identity.ToJsonString()),
        };
        if (intake is not null)
        {
            inputHashParts["intake_id"] = Id(intakeId!.Value);
            inputHashParts["text_hash"] = intake.TextHash;
        }

        // The stored references carry the pinned version ids too; the hash never covers them, so equal content
        // from any version shares a cache key.
        var inputRefs = new JsonObject();
        foreach (var (key, value) in inputHashParts)
        {
            inputRefs[key] = value?.DeepClone();
        }

        inputRefs["requirement_version_ids"] = versionIds;
        return (new GenerationSource(
            intake is not null ? [intakeId!.Value] : [],
            inputRefs.ToJsonString(),
            CanonicalHash.Compute(inputHashParts.ToJsonString()),
            records,
            [new("target_node_title", nodeTitle)],
            codePoints,
            ordered.Length + (intake is null ? 0 : 1),
            nodeId,
            [])
        { RequirementVersionIds = [.. ordered.Select(entry => entry.VersionId)] }, null);
    }

    private static string RequirementText(AuthoringGenerationSourceSql.RequirementRow row) =>
        string.IsNullOrEmpty(row.Body)
            ? "title: " + row.Title
            : "title: " + row.Title + "\n\n" + row.Body;

    private sealed record RequirementEntry(Guid RequirementId, Guid VersionId, string Text);
}
