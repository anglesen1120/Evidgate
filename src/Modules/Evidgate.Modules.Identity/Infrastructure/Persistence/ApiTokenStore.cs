using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Npgsql;

namespace Evidgate.Modules.Identity.Infrastructure.Persistence;

/// <summary>What the pre-tenant resolver knows about a prefix; proves nothing about the secret.</summary>
/// <param name="OrgId">The token's organization.</param>
/// <param name="ProjectId">The token's project.</param>
/// <param name="TokenId">The token row.</param>
/// <param name="Status"><c>active</c>, <c>expired</c> or <c>revoked</c> on the database clock.</param>
internal sealed record ApiTokenResolution(Guid OrgId, Guid ProjectId, Guid TokenId, string Status);

/// <summary>The one tenant-scoped read of an authentication.</summary>
/// <param name="TokenHmac">The stored HMAC of the secret.</param>
/// <param name="PepperVersion">The pepper it was computed with.</param>
/// <param name="Permissions">The permissions granted at creation.</param>
/// <param name="CreatedBy">The membership that created the token; the actor its actions are recorded as.</param>
/// <param name="CreatorPermissions">What the creating membership holds now.</param>
/// <param name="Live">True while the creator, the organization and the project are all active.</param>
/// <param name="TouchDue">True when <c>last_used_at</c> is older than the write interval.</param>
/// <param name="RouteProjectVisible">True when the route's project exists in the token's organization.</param>
internal sealed record ApiTokenRow(
    byte[] TokenHmac,
    int PepperVersion,
    string[] Permissions,
    Guid CreatedBy,
    string[] CreatorPermissions,
    bool Live,
    bool TouchDue,
    bool RouteProjectVisible);

/// <summary>Database access of API-token authentication; every call opens and closes its own scope.</summary>
internal sealed class ApiTokenStore(NpgsqlDataSource dataSource, ITenantScopeFactory scopes, ITenantDb db)
{
    private const string Touch = """
        update public.api_token
           set last_used_at = now()
         where org_id = @org_id
           and id = @token_id
           and (last_used_at is null or last_used_at <= now() - interval '60 seconds')
        """;

    public async ValueTask<ApiTokenResolution?> ResolveAsync(string prefix, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "select org_id, project_id, token_id, status from evidgate_resolve.resolve_api_token(@prefix)");
        command.Parameters.AddWithValue("prefix", prefix);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new ApiTokenResolution(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3))
            : null;
    }

    public async ValueTask<ApiTokenRow?> ReadAsync(
        ApiTokenResolution token,
        Guid? routeProject,
        CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(token.OrgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);

        return await db.QuerySingleOrDefaultAsync<ApiTokenRow>(
            IdentityAccessSql.ApiToken,
            new { org_id = token.OrgId, token_id = token.TokenId, route_project = routeProject },
            cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask TouchAsync(ApiTokenResolution token, CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(token.OrgId, token.ProjectId, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        await db.ExecuteAsync(Touch, new { org_id = token.OrgId, token_id = token.TokenId }, cancellationToken)
            .ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
