using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.ManualRuns;

/// <summary>
/// The manual-evidence reader over the caller's open tenant transaction. Every read is bounded and set-based, so
/// the statement count stays constant whatever the number of revisions, cases or selector ids.
/// </summary>
internal sealed class ManualEvidenceReader(ITenantDb db, ITenantScopeAccessor scopes) : IManualEvidenceReader
{
    /// <inheritdoc />
    public async ValueTask<ManualEvidenceRead> ReadBoundAsync(
        Guid projectId,
        Guid releaseId,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var rows = await db.QueryAsync<ManualEvidenceRevisionRow>(
            ManualEvidenceReaderSql.BoundRevisions,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                release_id = releaseId,
                limit = limit + 1,
            },
            cancellationToken).ConfigureAwait(false);
        if (rows.Count > limit)
        {
            return new ManualEvidenceRead([], true);
        }

        var revisions = new List<ManualEvidenceRevision>(rows.Count);
        foreach (var row in rows)
        {
            revisions.Add(new ManualEvidenceRevision(
                row.RevisionId,
                row.ManualRunId,
                row.ReleaseComponentsHash,
                row.ContentHash,
                row.ClosedAt,
                row.Readable,
                row.Readable ? ParseResults(row.Results) : []));
        }

        return new ManualEvidenceRead(revisions, false);
    }

    /// <inheritdoc />
    public async ValueTask<ManualRequiredCases> ResolveRequiredAsync(
        Guid projectId,
        ManualCaseSelector selector,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var nodeIds = selector.FeatureNodeIds.ToArray();
        var requirementIds = selector.RequirementIds.ToArray();
        var rows = await db.QueryAsync<ManualEvidenceRequiredRow>(
            ManualEvidenceReaderSql.RequiredCases,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                node_ids = nodeIds,
                ids = requirementIds,
                expected_nodes = nodeIds.Distinct().Count(),
                expected_requirements = requirementIds.Distinct().Count(),
                min_priority = selector.MinPriority,
                priority_only = nodeIds.Length == 0 && requirementIds.Length == 0 && selector.MinPriority is not null,
                limit = limit + 1,
            },
            cancellationToken).ConfigureAwait(false);
        var resolved = rows.Count > 0 && rows[0].SelectorResolved;
        if (rows.Count > limit)
        {
            return new ManualRequiredCases(resolved, true, []);
        }

        var cases = new List<ManualRequiredCase>(rows.Count);
        foreach (var row in rows)
        {
            if (row.CaseId is { } caseId)
            {
                cases.Add(new ManualRequiredCase(caseId, row.VersionId));
            }
        }

        return new ManualRequiredCases(resolved, false, cases);
    }

    /// <summary>
    /// Reads the frozen results array. Other members are ignored and a missing or null status stays null; a value
    /// of another shape is refused so it cannot be mistaken for no result or a pass.
    /// </summary>
    private static List<ManualCaseResult> ParseResults(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("manual evidence results is not a JSON array");
        }

        var results = new List<ManualCaseResult>(root.GetArrayLength());
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("manual_test_case_id", out var caseId) || caseId.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("authoring_version_id", out var versionId) || versionId.ValueKind != JsonValueKind.String)
            {
                throw new InvalidOperationException("manual evidence result lacks its case or version id");
            }

            string? status = null;
            if (item.TryGetProperty("status", out var statusElement))
            {
                status = statusElement.ValueKind switch
                {
                    JsonValueKind.String => statusElement.GetString(),
                    JsonValueKind.Null => null,
                    _ => throw new InvalidOperationException("manual evidence result status is not a string or null"),
                };
            }

            results.Add(new ManualCaseResult(caseId.GetGuid(), versionId.GetGuid(), status));
        }

        return results;
    }
}
