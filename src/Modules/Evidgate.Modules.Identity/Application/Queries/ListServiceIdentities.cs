using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Domain;
using Evidgate.Modules.Identity.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Identity.Application.Queries;

/// <summary><c>GET /v1/orgs/{o}/service-identities</c>: cursor page of the organization's identities, no key material.</summary>
/// <param name="OrgId">The organization from the route.</param>
/// <param name="Cursor">Opaque cursor of a previous page, or null for the first.</param>
/// <param name="Limit">Page size, already bounded by the route.</param>
internal sealed record ListServiceIdentitiesQuery(Guid OrgId, string? Cursor, int Limit)
    : IQuery<Result<ServiceIdentityListResponse>>;

/// <summary>Handler of <see cref="ListServiceIdentitiesQuery"/>; keyset order is <c>(created_at, id)</c>.</summary>
[Permission(Permissions.ServiceIdentity.Read)]
internal sealed class ListServiceIdentitiesQueryHandler(ITenantDb db, ITenantScopeAccessor scopes, TimeProvider clock)
    : IQueryHandler<ListServiceIdentitiesQuery, Result<ServiceIdentityListResponse>>
{
    private static readonly Error CursorMalformed =
        Error.Invalid("the cursor is not a value this endpoint issued", [new ErrorDetail("cursor", "malformed")]);

    /// <inheritdoc />
    public async ValueTask<Result<ServiceIdentityListResponse>> Handle(
        ListServiceIdentitiesQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Identity, nameof(ListServiceIdentitiesQuery));

        var orgId = scopes.Require().OrgId;
        if (query.OrgId != orgId)
        {
            return Result.Failure<ServiceIdentityListResponse>(ServiceIdentityErrors.NotFound);
        }

        DateTimeOffset? afterCreatedAt = null;
        Guid? afterId = null;

        if (query.Cursor is { } cursor)
        {
            if (!KeysetCursor.TryDecode(cursor, out var decodedAt, out var decodedId))
            {
                return Result.Failure<ServiceIdentityListResponse>(CursorMalformed);
            }

            afterCreatedAt = decodedAt;
            afterId = decodedId;
        }

        var rows = await db.QueryAsync<Row>(
            ServiceIdentitySql.List,
            new { org_id = orgId, cursor_created_at = afterCreatedAt, cursor_id = afterId, limit = query.Limit + 1 },
            cancellationToken).ConfigureAwait(false);

        var now = clock.GetUtcNow();
        var hasMore = rows.Count > query.Limit;
        var page = rows.Take(query.Limit).ToList();

        return Result.Success(new ServiceIdentityListResponse(
            page.Select(row => row.ToView(now)).ToList(),
            hasMore ? KeysetCursor.Encode(page[^1].CreatedAt, page[^1].Id) : null));
    }

    private sealed class Row
    {
        public Guid Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public Guid PoolId { get; set; }

        public DateTimeOffset ExpiresAt { get; set; }

        public Guid? RotatedToId { get; set; }

        public DateTimeOffset? RotationEndsAt { get; set; }

        public DateTimeOffset? RevokedAt { get; set; }

        public DateTimeOffset? LastSeenAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public ServiceIdentityView ToView(DateTimeOffset now) => new(
            Id,
            Name,
            PoolId,
            ServiceIdentityStatus.At(RevokedAt, RotatedToId, ExpiresAt, now),
            ExpiresAt,
            RotatedToId,
            RotationEndsAt,
            RevokedAt,
            LastSeenAt,
            CreatedBy,
            CreatedAt);
    }
}
