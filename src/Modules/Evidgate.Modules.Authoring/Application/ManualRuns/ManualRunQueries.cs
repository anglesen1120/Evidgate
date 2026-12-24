using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Import;
using Evidgate.Modules.Authoring.Application.Queries;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.ManualRuns;
using Evidgate.Modules.Evidence.Contracts;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.ManualRuns;

/// <summary>One newest-first page of a project's manual runs (<c>GET /v1/projects/{p}/manual-runs</c>).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Cursor">The opaque cursor of the previous page, or null for the first page.</param>
/// <param name="Limit">The page size the route already bounded.</param>
/// <param name="RequestError">The first edge validation error, answered after authorization.</param>
internal sealed record ListManualRunsQuery(Guid ProjectId, string? Cursor, int Limit, Error? RequestError = null)
    : IQuery<Result<ManualRunListResponse>>;

/// <summary>Handler of <see cref="ListManualRunsQuery"/>: summaries with their pinned case counts, never a case.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class ListManualRunsQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IQueryHandler<ListManualRunsQuery, Result<ManualRunListResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ManualRunListResponse>> Handle(ListManualRunsQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ListManualRunsQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ManualRunListResponse>(scopeError);
        }

        if (query.RequestError is { } requestError)
        {
            return Result.Failure<ManualRunListResponse>(requestError);
        }

        DateTimeOffset? afterCreatedAt = null;
        Guid? afterId = null;
        if (query.Cursor is not null)
        {
            if (!KeysetCursor.TryDecodeDescending(query.Cursor, out var createdAt, out var id))
            {
                return Result.Failure<ManualRunListResponse>(AuthoringErrors.Invalid(
                    "/cursor", "invalid", "the cursor is not one this list issued"));
            }

            afterCreatedAt = createdAt;
            afterId = id;
        }

        if (await RequirementGate.RefusalAsync(db, scopes, principals, tenant, query.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure<ManualRunListResponse>(refusal);
        }

        var rows = await db.QueryAsync<ManualRunListRow>(
            ManualRunReadSql.List,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = query.ProjectId,
                after_created_at = afterCreatedAt,
                after_id = afterId,
                limit = query.Limit + 1,
            },
            cancellationToken).ConfigureAwait(false);

        var pageRows = rows.Take(query.Limit).ToList();
        var countsByRun = await ReadCountsAsync(
            db, scopes.Require().OrgId, query.ProjectId, [.. pageRows.Select(row => row.Id)], cancellationToken)
            .ConfigureAwait(false);
        var page = pageRows.Select(row => ToSummary(row, countsByRun)).ToList();
        var next = rows.Count > query.Limit
            ? KeysetCursor.EncodeDescending(RequirementTime.Utc(rows[query.Limit - 1].CreatedAt), rows[query.Limit - 1].Id)
            : null;

        return Result.Success(new ManualRunListResponse(page, next));
    }

    private static ManualRunSummaryDto ToSummary(
        ManualRunListRow row,
        IReadOnlyDictionary<Guid, ManualOutcomeCountsDto> countsByRun) =>
        new(
            row.Id,
            row.Name,
            row.BuildLabel,
            row.State,
            row.EnvironmentRevisionId,
            row.ReleaseId,
            row.CaseCount,
            countsByRun.GetValueOrDefault(row.Id, EmptyCounts),
            RequirementTime.Utc(row.CreatedAt),
            row.ClosedAt is { } closedAt ? RequirementTime.Utc(closedAt) : null);

    /// <summary>One set-based statement for every run of the page, whatever the page or case count.</summary>
    internal static async ValueTask<Dictionary<Guid, ManualOutcomeCountsDto>> ReadCountsAsync(
        ITenantDb db,
        Guid orgId,
        Guid projectId,
        IReadOnlyCollection<Guid> runIds,
        CancellationToken cancellationToken) =>
        (await db.QueryAsync<ManualRunCountsRow>(
            ManualOutcomeSql.RunCounts,
            new
            {
                org_id = orgId,
                project_id = projectId,
                run_ids = new ImportSql.TextArrayParameter([.. runIds.Select(id => id.ToString("D"))]),
            },
            cancellationToken).ConfigureAwait(false))
        .ToDictionary(
            row => row.ManualRunId,
            row => new ManualOutcomeCountsDto(row.Total, row.Passed, row.Failed, row.Blocked, row.Skipped, row.NotExecuted));

    internal static readonly ManualOutcomeCountsDto EmptyCounts = new(0, 0, 0, 0, 0, 0);
}

/// <summary>One run with a page of its pinned cases (<c>GET /v1/manual-runs/{r}</c>).</summary>
/// <param name="RunId">The run from the route.</param>
/// <param name="Cursor">The opaque cursor of the previous case page, or null for the first page.</param>
/// <param name="Limit">The page size the route already bounded.</param>
/// <param name="RequestError">The first edge validation error, answered after authorization.</param>
internal sealed record GetManualRunQuery(Guid RunId, string? Cursor, int Limit, Error? RequestError = null)
    : IQuery<Result<ManualRunDetailDto>>;

/// <summary>
/// Handler of <see cref="GetManualRunQuery"/>: it loads the run, then applies the caller's project scope to the run's
/// own project. A run of another tenant answers 404 like a missing one; a credential narrowed to a sibling project
/// is refused with 403.
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="files">Reads the linked files of the page's latest results in one statement.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class GetManualRunQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IManualEvidenceFiles files) : IQueryHandler<GetManualRunQuery, Result<ManualRunDetailDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ManualRunDetailDto>> Handle(GetManualRunQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(GetManualRunQuery));

        ArgumentNullException.ThrowIfNull(query);

        var orgId = scopes.Require().OrgId;
        var header = await db.QuerySingleOrDefaultAsync<ManualRunHeaderRow>(
            ManualRunReadSql.GetHeader,
            new { org_id = orgId, id = query.RunId },
            cancellationToken).ConfigureAwait(false);
        if (header is null)
        {
            return Result.Failure<ManualRunDetailDto>(ManualRunErrors.NotFound);
        }

        if (AuthoringRules.Project(header.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ManualRunDetailDto>(scopeError);
        }

        if (query.RequestError is { } requestError)
        {
            return Result.Failure<ManualRunDetailDto>(requestError);
        }

        int? afterPosition = null;
        if (query.Cursor is not null)
        {
            if (!ManualRunPositionCursor.TryDecode(query.Cursor, out var position))
            {
                return Result.Failure<ManualRunDetailDto>(AuthoringErrors.Invalid(
                    "/cursor", "invalid", "the cursor is not one this detail issued"));
            }

            afterPosition = position;
        }

        var rows = await db.QueryAsync<ManualRunCaseRow>(
            ManualRunReadSql.Cases,
            new
            {
                org_id = orgId,
                project_id = header.ProjectId,
                manual_run_id = header.Id,
                after_position = afterPosition,
                limit = query.Limit + 1,
            },
            cancellationToken).ConfigureAwait(false);

        var page = rows.Take(query.Limit).ToList();
        var filesByResult = await LatestResultFilesAsync(orgId, header.ProjectId, page, cancellationToken)
            .ConfigureAwait(false);
        var countsByRun = await ListManualRunsQueryHandler.ReadCountsAsync(
            db, orgId, header.ProjectId, [header.Id], cancellationToken)
            .ConfigureAwait(false);
        var cases = page.Select(r => ToCaseDto(r, filesByResult)).ToList();
        var next = rows.Count > query.Limit ? ManualRunPositionCursor.Encode(rows[query.Limit - 1].Position) : null;

        return Result.Success(new ManualRunDetailDto(
            header.Id,
            header.ProjectId,
            header.Name,
            header.BuildLabel,
            header.State,
            header.EnvironmentRevisionId,
            header.ReleaseId,
            header.CaseCount,
            countsByRun.GetValueOrDefault(header.Id, ListManualRunsQueryHandler.EmptyCounts),
            RequirementTime.Utc(header.CreatedAt),
            header.ClosedAt is { } closedAt ? RequirementTime.Utc(closedAt) : null,
            header.ManualEvidenceRevisionId,
            header.ContentHash,
            cases,
            next));
    }

    // One link statement and one file statement per page, whatever the case count.
    private async ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<ManualResultFileDto>>> LatestResultFilesAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyList<ManualRunCaseRow> page,
        CancellationToken cancellationToken)
    {
        var resultIds = page.Where(r => r.LatestResultId is not null).Select(r => r.LatestResultId!.Value).ToArray();
        if (resultIds.Length == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<ManualResultFileDto>>();
        }

        var links = await db.QueryAsync<ManualResultArtifactLinkRow>(
            ManualResultSql.ReadArtifacts,
            new { org_id = orgId, result_ids = resultIds },
            cancellationToken).ConfigureAwait(false);
        if (links.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<ManualResultFileDto>>();
        }

        var linksByArtifact = links.ToDictionary(l => l.ArtifactId);
        var stored = await files.ReadAsync(orgId, projectId, linksByArtifact.Keys, cancellationToken)
            .ConfigureAwait(false);
        var grouped = new Dictionary<Guid, List<ManualEvidenceFile>>();
        foreach (var file in stored)
        {
            if (!linksByArtifact.TryGetValue(file.ArtifactId, out var link))
            {
                continue;
            }

            if (!grouped.TryGetValue(link.ResultId, out var list))
            {
                grouped[link.ResultId] = list = [];
            }

            list.Add(file);
        }

        return ManualResultFileMapper.ByResult(grouped);
    }

    private static ManualRunCaseDto ToCaseDto(
        ManualRunCaseRow row,
        IReadOnlyDictionary<Guid, IReadOnlyList<ManualResultFileDto>> filesByResult)
    {
        var latest = row.LatestResultId is { } resultId
            ? new ManualResultDto(
                resultId,
                row.RunCaseId,
                row.LatestResultStatus!,
                row.LatestResultNote,
                row.LatestResultExecutedBy!.Value,
                RequirementTime.Utc(row.LatestResultExecutedAt!.Value),
                row.LatestResultSeq!.Value,
                filesByResult.TryGetValue(resultId, out var resultFiles) ? resultFiles : [])
            : null;

        return new ManualRunCaseDto(
            row.RunCaseId,
            row.ManualTestCaseId,
            row.AuthoringVersionId,
            row.VersionNo,
            row.Position,
            JsonSerializer.Deserialize<JsonElement>(row.Content),
            latest);
    }
}
