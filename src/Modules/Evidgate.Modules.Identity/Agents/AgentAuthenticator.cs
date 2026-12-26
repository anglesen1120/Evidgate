using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.Modules.Identity.Domain;
using Evidgate.Modules.Identity.Infrastructure.Persistence;
using Evidgate.Modules.Identity.Tokens;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Identity.Agents;

/// <summary>
/// The <c>Bearer</c> agent token of tenant routes. A valid token is not enough: the identity's row is read on every
/// request, so a revocation or an expiry binds the next request and not only the next exchange. A live token is still
/// refused on every route that does not open itself to agents.
/// </summary>
internal sealed class AgentAuthenticator(
    IHttpContextAccessor accessor,
    AgentTokens tokens,
    ServiceIdentityStore store,
    TimeProvider clock)
    : BearerTokenAuthenticator(accessor)
{
    /// <inheritdoc />
    protected override async ValueTask<BearerVerdict?> JudgeAsync(
        string token, Endpoint? endpoint, CancellationToken cancellationToken)
    {
        if (await tokens.ValidateAsync(token).ConfigureAwait(false) is not { } claims)
        {
            return null;
        }

        var open = endpoint?.Metadata.GetMetadata<AgentRouteMetadata>() is not null;
        return await JudgeAsync(claims, open, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<BearerVerdict> JudgeAsync(
        AgentClaims claims, bool routeOpen, CancellationToken cancellationToken)
    {
        var row = await store.ReadAsync(claims.OrgId, claims.IdentityId, cancellationToken).ConfigureAwait(false);
        if (row is null || !row.OrgActive || row.PoolId != claims.PoolId)
        {
            return new BearerVerdict(null, AgentErrors.Refused);
        }

        return ServiceIdentityStatus.AuthState(row.RevokedAt, row.RotationEndsAt, row.ExpiresAt, clock.GetUtcNow()) switch
        {
            ServiceIdentityStatus.Revoked => new BearerVerdict(null, AgentErrors.Revoked),
            ServiceIdentityStatus.Expired => new BearerVerdict(null, AgentErrors.Expired),
            _ => new BearerVerdict(
                new AuthenticatedCaller(
                    RequestPrincipal.Agent(claims.IdentityId, claims.PoolId, claims.Permissions),
                    claims.OrgId),
                routeOpen ? null : AgentErrors.NoRoute),
        };
    }
}
