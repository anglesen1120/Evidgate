using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.Queries;

/// <summary>A keyset page of the platform's closed role prompt template catalogue.</summary>
/// <param name="Locale">The exact locale filter, or null.</param>
/// <param name="OutputKind">The exact output kind filter, or null.</param>
/// <param name="Cursor">The opaque cursor of the next page, or null for the first page.</param>
/// <param name="Limit">The page size the route already bounded.</param>
/// <param name="RequestError">The first edge validation error, answered after authorization.</param>
internal sealed record ListRolePromptTemplatesQuery(
    string? Locale,
    string? OutputKind,
    string? Cursor,
    int Limit,
    Error? RequestError = null) : IQuery<Result<RolePromptTemplateListResponse>>;

/// <summary>
/// Handler of <see cref="ListRolePromptTemplatesQuery"/>: one bounded keyset statement over the read-only
/// catalogue, never selecting the reviewed body.
/// </summary>
/// <param name="db">The tenant-scoped data access.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class ListRolePromptTemplatesQueryHandler(
    ITenantDb db) : IQueryHandler<ListRolePromptTemplatesQuery, Result<RolePromptTemplateListResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<RolePromptTemplateListResponse>> Handle(
        ListRolePromptTemplatesQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ListRolePromptTemplatesQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (query.RequestError is { } requestError)
        {
            return Result.Failure<RolePromptTemplateListResponse>(requestError);
        }

        var hasCursor = false;
        DateTimeOffset cursorCreatedAt = default;
        Guid cursorId = Guid.Empty;

        if (query.Cursor is { Length: > 0 } cursor)
        {
            if (!KeysetCursor.TryDecode(cursor, out cursorCreatedAt, out cursorId))
            {
                return Result.Failure<RolePromptTemplateListResponse>(RoleProfileQueryErrors.InvalidCursor);
            }

            hasCursor = true;
        }

        var rows = await db.QueryAsync<RoleProfileSql.TemplateRow>(
            hasCursor ? RoleProfileSql.TemplateNextPage : RoleProfileSql.TemplateFirstPage,
            new
            {
                locale = query.Locale,
                output_kind = query.OutputKind,
                take = query.Limit + 1,
                cursor_created_at = cursorCreatedAt,
                cursor_id = cursorId,
            },
            cancellationToken).ConfigureAwait(false);

        var hasMore = rows.Count > query.Limit;
        var size = hasMore ? query.Limit : rows.Count;
        var items = new List<RolePromptTemplateView>(size);

        for (var index = 0; index < size; index++)
        {
            items.Add(RoleProfileModels.Template(rows[index]));
        }

        var nextCursor = hasMore
            ? KeysetCursor.Encode(rows[size - 1].CreatedAt, rows[size - 1].Id)
            : null;

        return Result.Success(new RolePromptTemplateListResponse(items, nextCursor));
    }
}
