using Evidgate.Modules.Identity.Authorization;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Options;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Agents;

/// <summary>What a valid agent token names.</summary>
internal sealed record AgentClaims(Guid OrgId, Guid PoolId, Guid IdentityId, string[] Permissions);

/// <summary>A minted token and when it stops being valid.</summary>
internal sealed record MintedAgentToken(string Token, DateTimeOffset ExpiresAt)
{
    /// <summary>The generated record form would print the token.</summary>
    public override string ToString() => nameof(MintedAgentToken);
}

/// <summary>
/// Mints and validates the 15-minute agent JWT: HS256 under a key derived from the CI signing key for this use
/// alone, so that no CI producer token verifies here and no agent token verifies as a CI producer's.
/// </summary>
internal sealed class AgentTokens(IOptions<CiAuthOptions> options, CiSecrets secrets, TimeProvider clock)
{
    internal const string TokenUse = "agent";

    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private readonly DerivedTokenSigner _signer = new(options, secrets, clock, "evidgate:agent-token:v1", TokenUse);

    /// <summary>Whether a signing key is configured (otherwise the exchange is off).</summary>
    public bool Enabled => _signer.Enabled;

    public MintedAgentToken Mint(Guid orgId, Guid poolId, Guid identityId)
    {
        var now = clock.GetUtcNow();
        var expires = now + Lifetime;
        var claims = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["sub"] = $"agent:{identityId:D}",
            ["org_id"] = orgId.ToString("D"),
            ["pool_id"] = poolId.ToString("D"),
            ["service_identity_id"] = identityId.ToString("D"),
            ["perm"] = PermissionEvaluator.AgentTokenPermissions.Order(StringComparer.Ordinal).ToArray(),
        };

        return new MintedAgentToken(_signer.Mint(claims, now, expires), expires);
    }

    /// <summary>The claims of a presented agent token, or null for anything else. The identity's status is not read here.</summary>
    public async ValueTask<AgentClaims?> ValidateAsync(string token)
    {
        if (await _signer.ReadValidAsync(token).ConfigureAwait(false) is not { } jwt
            || !DerivedTokenSigner.TryGetGuid(jwt, "org_id", out var org)
            || !DerivedTokenSigner.TryGetGuid(jwt, "pool_id", out var pool)
            || !DerivedTokenSigner.TryGetGuid(jwt, "service_identity_id", out var identity)
            || !jwt.TryGetPayloadValue<string[]>("perm", out var permissions)
            || !permissions.All(PermissionEvaluator.AgentTokenPermissions.Contains))
        {
            return null;
        }

        return new AgentClaims(org, pool, identity, permissions);
    }
}
