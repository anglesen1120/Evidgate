using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Evidgate.Modules.Identity.Authorization;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Options;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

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

    private const int MaxChars = 4096;

    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private static readonly JsonWebTokenHandler Handler = new() { MapInboundClaims = false };

    private readonly CiAuthOptions _options = options.Value;

    private readonly Lazy<SymmetricSecurityKey?> _key = new(() => secrets.SigningKey is { } key
        ? new SymmetricSecurityKey(HMACSHA256.HashData(key, "evidgate:agent-token:v1"u8.ToArray()))
        : null);

    private TokenValidationParameters? _validation;

    /// <summary>Whether a signing key is configured (otherwise the exchange is off).</summary>
    public bool Enabled => secrets.SigningKey is not null;

    public MintedAgentToken Mint(Guid orgId, Guid poolId, Guid identityId)
    {
        var key = _key.Value ?? throw new InvalidOperationException("no signing key is configured");
        var now = clock.GetUtcNow();
        var expires = now + Lifetime;

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            Claims = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["sub"] = $"agent:{identityId:D}",
                ["jti"] = Guid.CreateVersion7().ToString("D"),
                ["token_use"] = TokenUse,
                ["org_id"] = orgId.ToString("D"),
                ["pool_id"] = poolId.ToString("D"),
                ["service_identity_id"] = identityId.ToString("D"),
                ["perm"] = PermissionEvaluator.AgentTokenPermissions.Order(StringComparer.Ordinal).ToArray(),
            },
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
        };

        return new MintedAgentToken(Handler.CreateToken(descriptor), expires);
    }

    /// <summary>The claims of a presented agent token, or null for anything else. The identity's status is not read here.</summary>
    public async ValueTask<AgentClaims?> ValidateAsync(string token)
    {
        // Other bearer credentials come this way too: the unverified use claim spares them a validation that must fail.
        if (!Enabled || string.IsNullOrEmpty(token) || token.Length > MaxChars
            || !Handler.CanReadToken(token)
            || !TryRead(token, out var jwt)
            || !jwt.TryGetPayloadValue<string>("token_use", out var use) || use != TokenUse)
        {
            return null;
        }

        var result = await Handler.ValidateTokenAsync(jwt, Validation()).ConfigureAwait(false);

        if (!result.IsValid
            || !TryGetGuid(jwt, "org_id", out var org)
            || !TryGetGuid(jwt, "pool_id", out var pool)
            || !TryGetGuid(jwt, "service_identity_id", out var identity)
            || !jwt.TryGetPayloadValue<string[]>("perm", out var permissions)
            || !permissions.All(PermissionEvaluator.AgentTokenPermissions.Contains))
        {
            return null;
        }

        return new AgentClaims(org, pool, identity, permissions);
    }

    private TokenValidationParameters Validation() => _validation ??= new TokenValidationParameters
    {
        ValidIssuer = _options.Issuer,
        ValidAudience = _options.Audience,
        IssuerSigningKey = _key.Value,
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        RequireExpirationTime = true,
        RequireSignedTokens = true,
        ClockSkew = TimeSpan.FromSeconds(30),
        LifetimeValidator = (notBefore, expires, _, parameters) =>
            LifetimeCheck.IsWithin(clock.GetUtcNow(), notBefore, expires, parameters.ClockSkew),
    };

    private static bool TryRead(string token, [NotNullWhen(true)] out JsonWebToken? jwt)
    {
        try
        {
            jwt = new JsonWebToken(token);
        }
        catch (ArgumentException)
        {
            jwt = null;
        }

        return jwt is not null;
    }

    private static bool TryGetGuid(JsonWebToken jwt, string name, out Guid value)
    {
        value = default;

        return jwt.TryGetPayloadValue<string>(name, out var text)
            && Guid.TryParseExact(text, "D", out value)
            && value != Guid.Empty;
    }
}
