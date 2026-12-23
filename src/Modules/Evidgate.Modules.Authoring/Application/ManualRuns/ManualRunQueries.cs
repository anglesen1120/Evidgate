using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Queries;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.ManualRuns;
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

        var page = rows.Take(query.Limit)
            .Select(row => new ManualRunSummaryDto(
                row.Id,
                row.Name,
                row.BuildLabel,
                row.State,
                row.EnvironmentRevisionId,
                row.ReleaseId,
                row.CaseCount,
                RequirementTime.Utc(row.CreatedAt)))
            .ToList();
        var next = rows.Count > query.Limit
            ? KeysetCursor.EncodeDescending(RequirementTime.Utc(rows[query.Limit - 1].CreatedAt), rows[query.Limit - 1].Id)
            : null;

        return Result.Success(new ManualRunListResponse(page, next));
    }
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
[Permission(Permissions.Authoring.Read)]
internal sealed class GetManualRunQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IQueryHandler<GetManualRunQuery, Result<ManualRunDetailDto>>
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

        var cases = rows.Take(query.Limit).Select(ToCaseDto).ToList();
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
            RequirementTime.Utc(header.CreatedAt),
            cases,
            next));
    }

    private static ManualRunCaseDto ToCaseDto(ManualRunCaseRow row)
    {
        var latest = row.LatestResultId is { } resultId
            ? new ManualResultDto(
                resultId,
                row.RunCaseId,
                row.LatestResultStatus!,
                row.LatestResultNote,
                row.LatestResultExecutedBy!.Value,
                RequirementTime.Utc(row.LatestResultExecutedAt!.Value),
                row.LatestResultSeq!.Value)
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
