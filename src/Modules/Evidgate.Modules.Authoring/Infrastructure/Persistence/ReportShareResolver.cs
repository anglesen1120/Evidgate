using Npgsql;

namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>The tenant, project and share id behind a public share-token prefix.</summary>
/// <param name="OrgId">The organization that owns the share.</param>
/// <param name="ProjectId">The project that owns the report.</param>
/// <param name="ShareId">The <c>test_report_share.id</c>.</param>
internal sealed record ReportShareResolution(Guid OrgId, Guid ProjectId, Guid ShareId);

/// <summary>
/// Resolves a public share-token prefix through the pre-tenant definer, without reading a tenant's RLS table. The
/// definer returns ids only: revocation and expiry are judged later, inside the tenant scope, after the HMAC is proven.
/// </summary>
/// <param name="dataSource">The application connection pool.</param>
internal sealed class ReportShareResolver(NpgsqlDataSource dataSource)
{
    /// <summary>The organization, project and share id behind <paramref name="prefix"/>, or null when none exists.</summary>
    /// <param name="prefix">The 12-character prefix the token parser accepted.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async ValueTask<ReportShareResolution?> ResolveAsync(string prefix, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "select org_id, project_id, share_id from evidgate_resolve.resolve_report_share(@prefix)");
        command.Parameters.AddWithValue("prefix", prefix);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new ReportShareResolution(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2));
    }
}
