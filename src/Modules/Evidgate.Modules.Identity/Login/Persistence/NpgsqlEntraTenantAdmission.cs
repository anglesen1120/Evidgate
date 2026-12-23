using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Identity.Login.Persistence;

/// <summary>
/// The only implementation of <see cref="IEntraTenantAdmission"/>: one call to the owner-scoped
/// <c>evidgate_resolve.entra_tenant_admits_user</c> function (0161), on the app-role data source and
/// outside any tenant scope (the login has no tenant yet).
/// </summary>
internal sealed class NpgsqlEntraTenantAdmission(NpgsqlDataSource dataSource) : IEntraTenantAdmission
{
    /// <inheritdoc />
    public async ValueTask<bool> AdmitsAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken)
    {
        // No tenant id is refused without a query: the policy requires a tenant, and a null would only
        // ask the database to answer the same false.
        if (tenantId is not { } tenant)
        {
            return false;
        }

        await using var command = dataSource.CreateCommand(
            "select evidgate_resolve.entra_tenant_admits_user(@user_id, @tenant_id)");
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenant });

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

        return result is true;
    }
}
