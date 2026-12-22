using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.Queries;

/// <summary>A keyset page of a project's custom role profiles, newest first.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Cursor">The opaque cursor of the next page, or null for the first page.</param>
/// <param name="Limit">The page size the route already bounded.</param>
/// <param name="RequestError">The first edge validation error, answered after authorization.</param>
internal sealed record ListRoleProfilesQuery(
    Guid ProjectId,
    string? Cursor,
    int Limit,
    Error? RequestError = null) : IQuery<Result<RoleProfileListResponse>>;

/// <summary>
/// Handler of <see cref="ListRoleProfilesQuery"/>: the project probe and one keyset page of identities with
/// their head version fields.
/// </summary>
/// <param name="db">The tenant-scoped data access.</param>
/// <param name="scopes">The request's tenant scope.</param>
/// <param name="principals">The request principal.</param>
/// <param name="tenant">The request tenant context.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class ListRoleProfilesQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IQueryHandler<ListRoleProfilesQuery, Result<RoleProfileListResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<RoleProfileListResponse>> Handle(
        ListRoleProfilesQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ListRoleProfilesQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<RoleProfileListResponse>(scopeError);
        }

        if (query.RequestError is { } requestError)
        {
            return Result.Failure<RoleProfileListResponse>(requestError);
        }

        var hasCursor = false;
        DateTimeOffset cursorCreatedAt = default;
        Guid cursorId = Guid.Empty;

        if (query.Cursor is { Length: > 0 } cursor)
        {
            if (!KeysetCursor.TryDecodeDescending(cursor, out cursorCreatedAt, out cursorId))
            {
                return Result.Failure<RoleProfileListResponse>(RoleProfileQueryErrors.InvalidCursor);
            }

            hasCursor = true;
        }

        var orgId = scopes.Require().OrgId;

        if (await db.ScalarAsync<int?>(
                RoleProfileSql.ProjectExists,
                new { org_id = orgId, project_id = query.ProjectId },
                cancellationToken).ConfigureAwait(false) is null)
        {
            return Result.Failure<RoleProfileListResponse>(AuthoringRules.ProjectNotFound);
        }

        var rows = await db.QueryAsync<RoleProfileSql.ProfileListRow>(
            hasCursor ? RoleProfileSql.ProfileListNextPage : RoleProfileSql.ProfileListFirstPage,
            new
            {
                org_id = orgId,
                project_id = query.ProjectId,
                take = RoleProfilePage.Take(query.Limit),
                cursor_created_at = cursorCreatedAt,
                cursor_id = cursorId,
            },
            cancellationToken).ConfigureAwait(false);

        var (items, nextCursor) = RoleProfilePage.Descending(rows, query.Limit, RoleProfileModels.Summary);

        return Result.Success(new RoleProfileListResponse(items, nextCursor));
    }
}

/// <summary>One role profile version by number, or the head when the version is omitted.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ProfileId">The profile from the route.</param>
/// <param name="VersionNo">The exact version number, or null for the head.</param>
/// <param name="RequestError">The first edge validation error, answered after authorization.</param>
internal sealed record GetRoleProfileQuery(
    Guid ProjectId,
    Guid ProfileId,
    int? VersionNo,
    Error? RequestError = null) : IQuery<Result<RoleProfile>>;

/// <summary>
/// Handler of <see cref="GetRoleProfileQuery"/>: one statement carrying the project's liveness, so a foreign
/// project, a profile of another project and an unknown version are all one 404.
/// </summary>
/// <param name="db">The tenant-scoped data access.</param>
/// <param name="scopes">The request's tenant scope.</param>
/// <param name="principals">The request principal.</param>
/// <param name="tenant">The request tenant context.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class GetRoleProfileQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IQueryHandler<GetRoleProfileQuery, Result<RoleProfile>>
{
    /// <inheritdoc />
    public async ValueTask<Result<RoleProfile>> Handle(
        GetRoleProfileQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(GetRoleProfileQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<RoleProfile>(scopeError);
        }

        if (query.RequestError is { } requestError)
        {
            return Result.Failure<RoleProfile>(requestError);
        }

        var statement = query.VersionNo is null ? RoleProfileSql.Head : RoleProfileSql.VersionByNo;
        var row = await db.QuerySingleOrDefaultAsync<RoleProfileSql.ProfileRow>(
            statement,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = query.ProjectId,
                profile_id = query.ProfileId,
                version_no = query.VersionNo ?? 0,
            },
            cancellationToken).ConfigureAwait(false);

        return row is null
            ? Result.Failure<RoleProfile>(RoleProfileQueryErrors.ProfileNotFound)
            : Result.Success(RoleProfileModels.Profile(row));
    }
}

/// <summary>A keyset page of one profile's version timeline, newest first.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ProfileId">The profile from the route.</param>
/// <param name="Cursor">The opaque cursor of the next page, or null for the first page.</param>
/// <param name="Limit">The page size the route already bounded.</param>
/// <param name="RequestError">The first edge validation error, answered after authorization.</param>
internal sealed record ListRoleProfileVersionsQuery(
    Guid ProjectId,
    Guid ProfileId,
    string? Cursor,
    int Limit,
    Error? RequestError = null) : IQuery<Result<RoleProfileVersionListResponse>>;

/// <summary>
/// Handler of <see cref="ListRoleProfileVersionsQuery"/>: the profile probe and one keyset page of the version
/// summaries, highest version number first.
/// </summary>
/// <param name="db">The tenant-scoped data access.</param>
/// <param name="scopes">The request's tenant scope.</param>
/// <param name="principals">The request principal.</param>
/// <param name="tenant">The request tenant context.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class ListRoleProfileVersionsQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IQueryHandler<ListRoleProfileVersionsQuery, Result<RoleProfileVersionListResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<RoleProfileVersionListResponse>> Handle(
        ListRoleProfileVersionsQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ListRoleProfileVersionsQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<RoleProfileVersionListResponse>(scopeError);
        }

        if (query.RequestError is { } requestError)
        {
            return Result.Failure<RoleProfileVersionListResponse>(requestError);
        }

        var hasCursor = false;
        Guid cursorId = Guid.Empty;

        if (query.Cursor is { Length: > 0 } cursor)
        {
            if (!KeysetCursor.TryDecodeDescending(cursor, out _, out cursorId))
            {
                return Result.Failure<RoleProfileVersionListResponse>(RoleProfileQueryErrors.InvalidCursor);
            }

            hasCursor = true;
        }

        var orgId = scopes.Require().OrgId;

        if (await ProbeAsync(orgId, query, hasCursor, cursorId, cancellationToken).ConfigureAwait(false) is { } probeError)
        {
            return Result.Failure<RoleProfileVersionListResponse>(probeError);
        }

        var rows = await db.QueryAsync<RoleProfileSql.VersionRow>(
            hasCursor ? RoleProfileSql.VersionListNextPage : RoleProfileSql.VersionListFirstPage,
            new
            {
                org_id = orgId,
                project_id = query.ProjectId,
                profile_id = query.ProfileId,
                take = RoleProfilePage.Take(query.Limit),
                cursor_id = cursorId,
            },
            cancellationToken).ConfigureAwait(false);

        var (items, nextCursor) = RoleProfilePage.Descending(rows, query.Limit, RoleProfileModels.Version);

        return Result.Success(new RoleProfileVersionListResponse(items, nextCursor));
    }

    private async ValueTask<Error?> ProbeAsync(
        Guid orgId,
        ListRoleProfileVersionsQuery query,
        bool hasCursor,
        Guid cursorId,
        CancellationToken cancellationToken)
    {
        if (await db.ScalarAsync<int?>(
                RoleProfileSql.ProfileExists,
                new { org_id = orgId, project_id = query.ProjectId, profile_id = query.ProfileId },
                cancellationToken).ConfigureAwait(false) is null)
        {
            return RoleProfileQueryErrors.ProfileNotFound;
        }

        if (!hasCursor)
        {
            return null;
        }

        return await db.ScalarAsync<int?>(
                RoleProfileSql.VersionCursorExists,
                new { org_id = orgId, project_id = query.ProjectId, profile_id = query.ProfileId, cursor_id = cursorId },
                cancellationToken).ConfigureAwait(false) is null
            ? RoleProfileQueryErrors.InvalidCursor
            : null;
    }
}

/// <summary>The shared refusals of the role profile read handlers.</summary>
internal static class RoleProfileQueryErrors
{
    /// <summary>The 404 of an unknown, foreign or sibling-project profile.</summary>
    internal static Error ProfileNotFound =>
        AuthoringErrors.NotFound("no role profile with that id is visible in this project");

    /// <summary>The 422 of a cursor this endpoint did not issue.</summary>
    internal static Error InvalidCursor => Error.Invalid(
        "the cursor is not a value this endpoint issued",
        [new ErrorDetail("/cursor", "invalid")]);
}
