using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Catalog.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Catalog.Application.Queries;

/// <summary>Cursor page of a project's imported identities (<c>GET /v1/projects/{p}/case-import-mappings</c>).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="State">The state filter; null means <c>unmapped</c>.</param>
/// <param name="Cursor">Opaque cursor, or null.</param>
/// <param name="Limit">Page size, 1–200.</param>
internal sealed record ListCaseImportMappingsQuery(Guid ProjectId, string? State, string? Cursor, int Limit)
    : IQuery<Result<CaseImportMappingListResponse>>;

/// <summary>Handler of <see cref="ListCaseImportMappingsQuery"/>: project check, then one keyset statement.</summary>
[Permission(Permissions.Case.Read)]
internal sealed class ListCaseImportMappingsQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant)
    : IQueryHandler<ListCaseImportMappingsQuery, Result<CaseImportMappingListResponse>>
{
    private const string DefaultState = "unmapped";

    /// <inheritdoc />
    public async ValueTask<Result<CaseImportMappingListResponse>> Handle(ListCaseImportMappingsQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Catalog, nameof(ListCaseImportMappingsQuery));

        if (CatalogScope.Project(query.ProjectId, principals, tenant) is { } mismatch)
        {
            return Result.Failure<CaseImportMappingListResponse>(mismatch);
        }

        var state = query.State ?? DefaultState;
        if (state is not ("unmapped" or "mapped" or "conflicted"))
        {
            return Result.Failure<CaseImportMappingListResponse>(Error.Invalid("state is unmapped, mapped or conflicted", [new ErrorDetail("state", "invalid_value")]));
        }

        DateTimeOffset createdAt = default;
        Guid id = default;
        if (query.Cursor is not null && !KeysetCursor.TryDecode(query.Cursor, out createdAt, out id))
        {
            return Result.Failure<CaseImportMappingListResponse>(Error.Invalid("the cursor is not a value this endpoint issued", [new ErrorDetail("cursor", "malformed")]));
        }

        var exists = await db.ScalarAsync<int?>(CatalogReadSql.ProjectExists, new { project_id = query.ProjectId }, cancellationToken).ConfigureAwait(false);
        if (exists is null)
        {
            return Result.Failure<CaseImportMappingListResponse>(CatalogErrors.ProjectNotFound);
        }

        var rows = await db.QueryAsync<CaseImportRow>(
            query.Cursor is null ? CaseImportSql.FirstPage : CaseImportSql.NextPage,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = query.ProjectId,
                state,
                cursor_created_at = createdAt,
                cursor_id = id,
                limit = query.Limit + 1,
            },
            cancellationToken).ConfigureAwait(false);

        var hasMore = rows.Count > query.Limit;
        var page = (hasMore ? rows.Take(query.Limit) : rows).Select(row => row.ToDto()).ToList();

        return Result.Success(new CaseImportMappingListResponse(page, hasMore ? KeysetCursor.Encode(page[^1].CreatedAt, page[^1].Id) : null));
    }
}
