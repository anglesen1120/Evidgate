using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Authoring.Application.Queries;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.Reports;

/// <summary>One newest-first page of a report's share links (<c>GET …/authoring/reports/{r}/shares</c>).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ReportId">The report from the route.</param>
/// <param name="Cursor">The opaque cursor of the previous page, or null for the first page.</param>
/// <param name="Limit">The page size the route already bounded.</param>
/// <param name="RequestError">The first edge validation error, answered after authorization.</param>
internal sealed record ListTestReportSharesQuery(
    Guid ProjectId,
    Guid ReportId,
    string? Cursor,
    int Limit,
    Error? RequestError = null) : IQuery<Result<TestReportShareListResponse>>;

/// <summary>Handler of <see cref="ListTestReportSharesQuery"/>: metadata and derived status only, never a token or hash.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="store">The share table and report existence read.</param>
[Permission(Permissions.Project.Write)]
internal sealed class ListTestReportSharesQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    TestReportShareStore store) : IQueryHandler<ListTestReportSharesQuery, Result<TestReportShareListResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<TestReportShareListResponse>> Handle(
        ListTestReportSharesQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ListTestReportSharesQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (await RequirementGate.RefusalAsync(db, scopes, principals, tenant, query.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure<TestReportShareListResponse>(refusal);
        }

        if (query.RequestError is { } requestError)
        {
            return Result.Failure<TestReportShareListResponse>(requestError);
        }

        DateTimeOffset? afterCreatedAt = null;
        Guid? afterId = null;
        if (query.Cursor is not null)
        {
            if (!KeysetCursor.TryDecodeDescending(query.Cursor, out var createdAt, out var id))
            {
                return Result.Failure<TestReportShareListResponse>(
                    AuthoringErrors.Invalid("/cursor", "invalid", "the cursor is not one this list issued"));
            }

            afterCreatedAt = createdAt;
            afterId = id;
        }

        var orgId = scopes.Require().OrgId;
        if (!await store.ReportExistsAsync(orgId, query.ProjectId, query.ReportId, cancellationToken).ConfigureAwait(false))
        {
            return Result.Failure<TestReportShareListResponse>(TestReportShareErrors.ReportNotFound);
        }

        var rows = await store.ListAsync(
            orgId,
            query.ProjectId,
            query.ReportId,
            afterCreatedAt,
            afterId,
            query.Limit + 1,
            cancellationToken).ConfigureAwait(false);
        var page = rows.Take(query.Limit)
            .Select(row => new TestReportShareDto(
                row.Id,
                row.Status,
                RequirementTime.Utc(row.CreatedAt),
                RequirementTime.Utc(row.ExpiresAt),
                row.RevokedAt is { } revokedAt ? RequirementTime.Utc(revokedAt) : null))
            .ToList();
        var next = rows.Count > query.Limit
            ? KeysetCursor.EncodeDescending(RequirementTime.Utc(rows[query.Limit - 1].CreatedAt), rows[query.Limit - 1].Id)
            : null;

        return Result.Success(new TestReportShareListResponse(page, next));
    }
}

/// <summary>The public read of one shared report (<c>GET /v1/shared-report</c>).</summary>
/// <param name="ProjectId">The project the resolver named.</param>
/// <param name="ShareId">The share the resolver named.</param>
/// <param name="Secret">The presented secret half.</param>
internal sealed record ReadSharedTestReportQuery(Guid ProjectId, Guid ShareId, string Secret)
    : IQuery<Result<SharedTestReportDto>>;

/// <summary>
/// Handler of <see cref="ReadSharedTestReportQuery"/>: the tenant-scoped read is the one authoritative revoke and
/// expiry check, then the HMAC is proven, then the snapshot is projected without <c>scope.selected_ids</c> (section
/// data keeps its own entity ids). Every refusal is the same 404 error instance.
/// </summary>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The service principal the route published for this share.</param>
/// <param name="tenant">The tenant the resolver published.</param>
/// <param name="store">The share table and report snapshot read.</param>
/// <param name="shareTokens">The share-token port.</param>
[CredentialAuthenticated]
internal sealed class ReadSharedTestReportQueryHandler(
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    TestReportShareStore store,
    IShareTokens shareTokens) : IQueryHandler<ReadSharedTestReportQuery, Result<SharedTestReportDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<SharedTestReportDto>> Handle(
        ReadSharedTestReportQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ReadSharedTestReportQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (!IsPublishedFor(query))
        {
            return Result.Failure<SharedTestReportDto>(TestReportShareErrors.SharedReportNotFound);
        }

        var row = await store.ReadSharedAsync(
            scopes.Require().OrgId,
            query.ProjectId,
            query.ShareId,
            cancellationToken).ConfigureAwait(false);

        if (row is null || !shareTokens.Matches(row.PepperVersion, query.Secret, row.TokenHmac))
        {
            return Result.Failure<SharedTestReportDto>(TestReportShareErrors.SharedReportNotFound);
        }

        return Result.Success(Project(row));
    }

    // The route publishes the resolver's answer as both tenant and principal; anything else is refused like a bad token.
    private bool IsPublishedFor(ReadSharedTestReportQuery query) =>
        principals.Current is { Kind: PrincipalKind.ServicePrincipal } caller
        && caller.ProjectScope == query.ProjectId
        && string.Equals(caller.CredentialId, query.ShareId.ToString("D"), StringComparison.Ordinal)
        && tenant.Current?.ProjectId == query.ProjectId;

    private static SharedTestReportDto Project(SharedReportRow row)
    {
        var sections = JsonSerializer.Deserialize<List<string>>(row.Sections) ?? [];
        var payload = JsonNode.Parse(row.Payload) as JsonObject ?? new JsonObject();

        if (payload["scope"] is JsonObject scope)
        {
            scope.Remove("selected_ids");
        }

        return new SharedTestReportDto(
            row.ScopeKind,
            row.Language,
            RequirementTime.Utc(row.CreatedAt),
            RequirementTime.Utc(row.ExpiresAt),
            row.SchemaVersion,
            sections,
            JsonSerializer.SerializeToElement(payload));
    }
}
