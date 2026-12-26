using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Npgsql;

namespace Evidgate.Modules.Identity.Hosted;

/// <summary>A worker's public key, and whether the worker is active and unexpired by the database clock.</summary>
internal sealed record HostedWorkerKey(byte[] PublicKey, bool Usable);

/// <summary>
/// What the worker exchange and each hosted request read. The workers are platform rows with no organization, so the
/// definers are called outside any tenant transaction.
/// </summary>
internal sealed class HostedWorkerStore(NpgsqlDataSource dataSource, ITenantScopeFactory scopes, ITenantDb db)
{
    public async ValueTask<HostedWorkerKey?> ResolveAsync(Guid workerId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "select public_key, usable from evidgate_resolve.resolve_hosted_worker(@id)");
        command.Parameters.AddWithValue("id", workerId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new HostedWorkerKey(
                await reader.GetFieldValueAsync<byte[]>(0, cancellationToken).ConfigureAwait(false),
                reader.GetBoolean(1))
            : null;
    }

    /// <summary>Records one assertion id; false when the worker spent it before.</summary>
    public async ValueTask<bool> SpendAssertionAsync(
        Guid workerId, string assertionId, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "select evidgate.spend_hosted_worker_assertion(@worker, @assertion_id, @expires_at)");
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("assertion_id", assertionId);
        command.Parameters.AddWithValue("expires_at", expiresAt);

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    /// <summary>A job token stops with its organization, as an agent's does.</summary>
    public async ValueTask<bool> IsOrgActiveAsync(Guid orgId, CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);

        return await db.QuerySingleOrDefaultAsync<bool>(
            "select status = 'active' from public.organization where id = @org_id",
            new { org_id = orgId },
            cancellationToken).ConfigureAwait(false);
    }
}
