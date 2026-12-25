using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Npgsql;

namespace Evidgate.Modules.Identity.Infrastructure.Persistence;

/// <summary>The tenant and pool the pre-tenant lookup names for an identity id; it proves nothing about the caller.</summary>
internal sealed record ServiceIdentityLocation(Guid OrgId, Guid PoolId);

/// <summary>An identity as the exchange and each agent request read it.</summary>
internal sealed class ServiceIdentityRow
{
    public Guid PoolId { get; set; }

    public byte[] PublicKey { get; set; } = [];

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public DateTimeOffset? RotationEndsAt { get; set; }

    public bool OrgActive { get; set; }
}

/// <summary>The reads that happen outside a command: every call opens and closes its own scope.</summary>
internal sealed class ServiceIdentityStore(NpgsqlDataSource dataSource, ITenantScopeFactory scopes, ITenantDb db)
{
    public async ValueTask<ServiceIdentityLocation?> ResolveAsync(Guid identityId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "select org_id, pool_id from evidgate_resolve.resolve_service_identity(@id)");
        command.Parameters.AddWithValue("id", identityId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new ServiceIdentityLocation(reader.GetGuid(0), reader.GetGuid(1))
            : null;
    }

    public async ValueTask<ServiceIdentityRow?> ReadAsync(Guid orgId, Guid identityId, CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);

        return await db.QuerySingleOrDefaultAsync<ServiceIdentityRow>(
            ServiceIdentitySql.Read,
            new { org_id = orgId, id = identityId },
            cancellationToken).ConfigureAwait(false);
    }
}
