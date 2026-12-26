using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Options;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Evidgate.Modules.Identity.Agents;

/// <summary>
/// The HS256 signing and validation every machine token of this module shares: a key derived from the CI signing key
/// under one label, and one <c>token_use</c>. A token of another use or label fails before or at validation, so no
/// kind of token verifies as another.
/// </summary>
internal sealed class DerivedTokenSigner(
    IOptions<CiAuthOptions> options,
    CiSecrets secrets,
    TimeProvider clock,
    string keyLabel,
    string tokenUse)
{
    private const int MaxChars = 4096;

    private static readonly JsonWebTokenHandler Handler = new() { MapInboundClaims = false };

    private readonly CiAuthOptions _options = options.Value;

    private readonly Lazy<SymmetricSecurityKey?> _key = new(() => secrets.SigningKey is { } key
        ? new SymmetricSecurityKey(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(keyLabel)))
        : null);

    private TokenValidationParameters? _validation;

    /// <summary>Whether a signing key is configured (otherwise no token of this use exists).</summary>
    public bool Enabled => secrets.SigningKey is not null;

    /// <summary>Signs <paramref name="claims"/> with a fresh <c>jti</c> and this signer's <c>token_use</c>.</summary>
    public string Mint(Dictionary<string, object> claims, DateTimeOffset now, DateTimeOffset expires)
    {
        ArgumentNullException.ThrowIfNull(claims);

        var key = _key.Value ?? throw new InvalidOperationException("no signing key is configured");
        claims["jti"] = Guid.CreateVersion7().ToString("D");
        claims["token_use"] = tokenUse;

        return Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            Claims = claims,
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
        });
    }

    /// <summary>The validated token, or null for anything else: another use, key, issuer, audience or lifetime.</summary>
    public async ValueTask<JsonWebToken?> ReadValidAsync(string token)
    {
        // Other bearer credentials come this way too: the unverified use claim spares them a validation that must fail.
        if (!Enabled || string.IsNullOrEmpty(token) || token.Length > MaxChars
            || !Handler.CanReadToken(token)
            || !TryRead(token, out var jwt)
            || !jwt.TryGetPayloadValue<string>("token_use", out var use) || use != tokenUse)
        {
            return null;
        }

        var result = await Handler.ValidateTokenAsync(jwt, Validation()).ConfigureAwait(false);

        return result.IsValid ? jwt : null;
    }

    /// <summary>A claim holding a non-empty GUID in its <c>D</c> form.</summary>
    public static bool TryGetGuid(JsonWebToken jwt, string name, out Guid value)
    {
        value = default;

        return jwt.TryGetPayloadValue<string>(name, out var text)
            && Guid.TryParseExact(text, "D", out value)
            && value != Guid.Empty;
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
}
