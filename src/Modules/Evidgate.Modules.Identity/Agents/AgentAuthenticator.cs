using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.SharedKernel.Results;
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
    : ICallerAuthenticator, ICallerRefusalAuthenticator
{
    private const string Scheme = "Bearer ";

    private static readonly object VerdictKey = new();

    /// <inheritdoc />
    public async ValueTask<AuthenticatedCaller?> AuthenticateAsync(
        ICallerRequest request,
        CancellationToken cancellationToken) =>
        (await VerdictAsync(request, cancellationToken).ConfigureAwait(false))?.Caller;

    /// <inheritdoc />
    public async ValueTask<Error?> RefuseAsync(ICallerRequest request, CancellationToken cancellationToken) =>
        (await VerdictAsync(request, cancellationToken).ConfigureAwait(false))?.Refusal;

    private async ValueTask<Verdict?> VerdictAsync(ICallerRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var header = request.Header("Authorization");
        if (header is null
            || !header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
            || accessor.HttpContext is not { } http)
        {
            return null;
        }

        if (http.Items.TryGetValue(VerdictKey, out var memo))
        {
            return (Verdict?)memo;
        }

        var token = header[Scheme.Length..].Trim();
        var claims = ApiTokenFormat.IsApiToken(token)
            ? null
            : await tokens.ValidateAsync(token).ConfigureAwait(false);
        var open = http.GetEndpoint()?.Metadata.GetMetadata<AgentRouteMetadata>() is not null;
        var verdict = claims is null ? null : await JudgeAsync(claims, open, cancellationToken).ConfigureAwait(false);
        http.Items[VerdictKey] = verdict;

        return verdict;
    }

    private async ValueTask<Verdict> JudgeAsync(AgentClaims claims, bool routeOpen, CancellationToken cancellationToken)
    {
        var row = await store.ReadAsync(claims.OrgId, claims.IdentityId, cancellationToken).ConfigureAwait(false);
        if (row is null || !row.OrgActive || row.PoolId != claims.PoolId)
        {
            return new Verdict(null, AgentErrors.Refused);
        }

        return ServiceIdentityStatus.AuthState(row.RevokedAt, row.RotationEndsAt, row.ExpiresAt, clock.GetUtcNow()) switch
        {
            ServiceIdentityStatus.Revoked => new Verdict(null, AgentErrors.Revoked),
            ServiceIdentityStatus.Expired => new Verdict(null, AgentErrors.Expired),
            _ => new Verdict(
                new AuthenticatedCaller(
                    RequestPrincipal.Agent(claims.IdentityId, claims.PoolId, claims.Permissions),
                    claims.OrgId),
                routeOpen ? null : AgentErrors.NoRoute),
        };
    }

    private sealed record Verdict(AuthenticatedCaller? Caller, Error? Refusal);
}
