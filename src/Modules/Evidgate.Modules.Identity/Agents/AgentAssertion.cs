using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Modules.Identity.Ci;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Evidgate.Modules.Identity.Agents;

/// <summary>A verified assertion: the id that may be used once, and when the assertion stops being presentable.</summary>
internal sealed record VerifiedAssertion(string Id, DateTimeOffset ExpiresAt);

/// <summary>
/// A machine's proof of possession (an agent's, or the hosted worker's): an ES256 JWT it signs itself, naming its
/// identity as issuer and subject, for the exchange's fixed audience, with a random <c>jti</c> and at most 60 seconds of life. The algorithm is pinned here and never
/// taken from the token, and no key is read from the token's header.
/// </summary>
internal static class AgentAssertion
{
    internal const string Audience = "urn:evidgate:agents:token";

    internal const int MaxChars = 2048;

    private const int MaxIdChars = 128;

    private const long MaxLifeSeconds = 60;

    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(30);

    private static readonly string[] KeyHeaders = ["jwk", "jku", "x5c", "x5u"];

    private static readonly JsonWebTokenHandler Handler = new() { MapInboundClaims = false };

    /// <summary>Who the assertion claims to be from, or null when it is not even shaped like one. Proves nothing.</summary>
    public static Guid? Claimant(string? assertion)
    {
        if (Read(assertion) is not { } jwt
            || jwt.Alg != SecurityAlgorithms.EcdsaSha256
            || KeyHeaders.Any(name => jwt.TryGetHeaderValue<object>(name, out _))
            || !jwt.TryGetPayloadValue<string>("iss", out var issuer))
        {
            return null;
        }

        return Guid.TryParseExact(issuer, "D", out var id)
            && id != Guid.Empty
            && string.Equals(issuer, id.ToString("D"), StringComparison.Ordinal)
                ? id
                : null;
    }

    /// <summary>The claims and signature of an assertion for one identity, or null for any refusal.</summary>
    /// <param name="assertion">A value <see cref="Claimant"/> accepted.</param>
    /// <param name="identityId">The identity it claims to be from.</param>
    /// <param name="publicKey">That identity's stored SubjectPublicKeyInfo.</param>
    /// <param name="now">The request's clock.</param>
    /// <param name="audience">The one exchange the assertion must be made for.</param>
    public static async ValueTask<VerifiedAssertion?> VerifyAsync(
        string assertion,
        Guid identityId,
        byte[] publicKey,
        DateTimeOffset now,
        string audience = Audience)
    {
        var subject = identityId.ToString("D");
        if (Read(assertion) is not { } jwt || ClaimsOf(jwt, subject, now) is not { } verified)
        {
            return null;
        }

        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(publicKey, out _);

        var result = await Handler.ValidateTokenAsync(jwt, new TokenValidationParameters
        {
            ValidIssuer = subject,
            ValidAudience = audience,
            // Not cached: the provider would outlive the key object disposed here.
            IssuerSigningKey = new ECDsaSecurityKey(key)
            {
                CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false },
            },
            ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ClockSkew = Skew,
            LifetimeValidator = (notBefore, expires, _, parameters) =>
                LifetimeCheck.IsWithin(now, notBefore, expires, parameters.ClockSkew),
        }).ConfigureAwait(false);

        return result.IsValid ? verified : null;
    }

    /// <summary>The claim rules that need no key: subject, one audience, id and a life of at most 60 seconds.</summary>
    private static VerifiedAssertion? ClaimsOf(JsonWebToken jwt, string subject, DateTimeOffset now)
    {
        if (!jwt.TryGetPayloadValue<string>("sub", out var sub)
            || !string.Equals(sub, subject, StringComparison.Ordinal)
            || jwt.Audiences.Count() != 1
            || !jwt.TryGetPayloadValue<string>("jti", out var id)
            || id is not { Length: > 0 and <= MaxIdChars }
            || !id.All(c => c is > ' ' and <= '~')
            || !jwt.TryGetPayloadValue<long>("iat", out var issuedAt)
            || !jwt.TryGetPayloadValue<long>("exp", out var expires))
        {
            return null;
        }

        // Ordered so that no subtraction can overflow: a non-negative issue time, then expiry after it.
        var latestIssue = now.Add(Skew).ToUnixTimeSeconds();

        return issuedAt >= 0 && issuedAt <= latestIssue && expires > issuedAt && expires - issuedAt <= MaxLifeSeconds
            ? new VerifiedAssertion(id, DateTimeOffset.FromUnixTimeSeconds(expires))
            : null;
    }

    private static JsonWebToken? Read(string? assertion)
    {
        if (string.IsNullOrEmpty(assertion) || assertion.Length > MaxChars)
        {
            return null;
        }

        try
        {
            // A five-part (encrypted) token has no readable claims, so it is not an assertion.
            var jwt = new JsonWebToken(assertion);
            return jwt.IsEncrypted ? null : jwt;
        }
        catch (Exception exception) when (exception is ArgumentException or SecurityTokenException or JsonException)
        {
            return null;
        }
    }
}
