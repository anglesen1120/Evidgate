using System.Security.Cryptography;
using System.Text;
using Evidgate.Modules.Identity.Ci;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Evidgate.Modules.Identity.Login.Oidc;

/// <summary>What a verifier checks beyond the signature, which every provider states for itself.</summary>
/// <param name="Audience">The client id the token must be issued to.</param>
/// <param name="ClockSkew">Tolerance applied to <c>exp</c> and <c>nbf</c>.</param>
/// <param name="IssuerAccepted">
/// Decides the <c>iss</c> claim. It sees the (signature-verified) token and the key that verified it, so a
/// provider whose issuer depends on a claim or on the key's own issuer can say so.
/// </param>
internal sealed record OidcTokenRules(string Audience, TimeSpan ClockSkew, Func<JsonWebToken, OidcSigningKey, bool> IssuerAccepted);

/// <summary>Outcome of <see cref="OidcTokenVerifier.VerifyAsync"/>: exactly one member is set.</summary>
/// <param name="Token">The verified token.</param>
/// <param name="Failure">The failure otherwise.</param>
internal readonly record struct OidcVerification(JsonWebToken? Token, LoginFailure? Failure)
{
    /// <summary>A verified token.</summary>
    public static OidcVerification Ok(JsonWebToken token) => new(token, null);

    /// <summary>A refusal.</summary>
    public static OidcVerification Fail(LoginFailure failure) => new(null, failure);
}

/// <summary>
/// The ID-token checks every OIDC login provider shares: RS256 only (an <c>alg</c> of <c>none</c> or HS256 is
/// never accepted, which closes algorithm confusion), the signature against the provider's published key for
/// the token's <c>kid</c>, the provider's issuer rule, the audience (with <c>azp</c> when <c>aud</c> has
/// several entries), the lifetime with the configured skew, and the nonce in constant time.
/// </summary>
/// <remarks>
/// No failure carries provider text: the result is typed, and the callback maps it to 401
/// <c>token_invalid</c> or 503 <c>unavailable</c>. Nothing this class observes (token, nonce, key id) is logged.
/// </remarks>
internal sealed class OidcTokenVerifier(IOidcKeyProvider keys, TimeProvider clock)
{
    /// <summary>Largest ID token accepted; anything longer is refused unread.</summary>
    internal const int MaxTokenLength = 8192;

    /// <summary>Largest nonce a request or a token may carry.</summary>
    internal const int MaxNonceLength = 512;

    /// <summary>Largest subject accepted (a provider subject is short; Google's <c>sub</c> is 21 digits today).</summary>
    internal const int MaxSubjectLength = 255;

    /// <summary>Largest email accepted (RFC 5321 path limit).</summary>
    internal const int MaxEmailLength = 320;

    /// <summary>Largest display name copied from the provider; a longer one is dropped, never truncated into a different name.</summary>
    internal const int MaxDisplayNameLength = 256;

    private static readonly JsonWebTokenHandler Handler = new() { MapInboundClaims = false };

    /// <summary>Verifies <paramref name="idToken"/> against <paramref name="expectedNonce"/> and <paramref name="rules"/>.</summary>
    /// <param name="idToken">The compact ID token the token endpoint returned.</param>
    /// <param name="expectedNonce">The nonce the start route stored; the token must echo it.</param>
    /// <param name="rules">The provider's audience, skew and issuer rule.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async ValueTask<OidcVerification> VerifyAsync(
        string idToken,
        string expectedNonce,
        OidcTokenRules rules,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rules);

        if (string.IsNullOrEmpty(idToken) || idToken.Length > MaxTokenLength)
        {
            return OidcVerification.Fail(LoginFailure.TokenInvalid);
        }

        JsonWebToken unverified;
        try
        {
            unverified = new JsonWebToken(idToken);
        }
        catch (ArgumentException)
        {
            return OidcVerification.Fail(LoginFailure.TokenInvalid);
        }

        // The header is untrusted: it only selects which published key to try. The algorithm is pinned below.
        if (string.IsNullOrEmpty(unverified.Kid) || unverified.Kid.Length > OidcJwksCache.MaxKeyIdLength)
        {
            return OidcVerification.Fail(LoginFailure.TokenInvalid);
        }

        if (!string.Equals(unverified.Alg, SecurityAlgorithms.RsaSha256, StringComparison.Ordinal))
        {
            return OidcVerification.Fail(LoginFailure.TokenInvalid);
        }

        OidcSigningKey? key;
        try
        {
            key = await keys.GetKeyAsync(unverified.Kid, cancellationToken);
        }
        catch (Exception ex) when (OidcProviderFailure.IsUnavailable(ex, cancellationToken))
        {
            return OidcVerification.Fail(LoginFailure.ProviderUnavailable);
        }

        if (key is null)
        {
            // Unknown kid, no refetch left inside the minimum refresh window: fail closed.
            return OidcVerification.Fail(LoginFailure.TokenInvalid);
        }

        TokenValidationResult result;
        try
        {
            result = await Handler.ValidateTokenAsync(idToken, ValidationParameters(key, rules)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException)
        {
            return OidcVerification.Fail(LoginFailure.TokenInvalid);
        }

        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt)
        {
            return OidcVerification.Fail(LoginFailure.TokenInvalid);
        }

        return AudienceIsOurs(jwt, rules.Audience) && NonceMatches(jwt, expectedNonce)
            ? OidcVerification.Ok(jwt)
            : OidcVerification.Fail(LoginFailure.TokenInvalid);
    }

    /// <summary>A bounded, non-blank string claim; false when absent, not a string, blank or longer than <paramref name="maxLength"/>.</summary>
    /// <param name="jwt">The verified token.</param>
    /// <param name="claim">The claim name.</param>
    /// <param name="maxLength">Longest accepted value.</param>
    /// <param name="value">The claim value on success.</param>
    internal static bool TryGetText(JsonWebToken jwt, string claim, int maxLength, out string value)
    {
        ArgumentNullException.ThrowIfNull(jwt);

        value = string.Empty;

        if (!jwt.TryGetPayloadValue<string>(claim, out var found) || string.IsNullOrWhiteSpace(found) || found.Length > maxLength)
        {
            return false;
        }

        value = found;

        return true;
    }

    private TokenValidationParameters ValidationParameters(OidcSigningKey key, OidcTokenRules rules) => new()
    {
        ValidAudience = rules.Audience,
        IssuerSigningKey = key.Key,
        ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        RequireExpirationTime = true,
        RequireSignedTokens = true,
        ClockSkew = rules.ClockSkew,
        IssuerValidator = (issuer, token, _) =>
            token is JsonWebToken jwt && rules.IssuerAccepted(jwt, key)
                ? issuer
                : throw new SecurityTokenInvalidIssuerException("the issuer is not accepted"),
        LifetimeValidator = (notBefore, expires, _, parameters) =>
            LifetimeCheck.IsWithin(clock.GetUtcNow(), notBefore, expires, parameters.ClockSkew),
    };

    /// <summary>
    /// A single-valued <c>aud</c> must equal the client id (the handler already enforced that). When the
    /// provider lists several audiences, <c>azp</c> must name this client, so a token minted for another
    /// client that merely lists ours is refused.
    /// </summary>
    private static bool AudienceIsOurs(JsonWebToken jwt, string audience)
    {
        if (jwt.Audiences.Count() <= 1)
        {
            return true;
        }

        return jwt.TryGetPayloadValue<string>("azp", out var authorizedParty)
               && string.Equals(authorizedParty, audience, StringComparison.Ordinal);
    }

    private static bool NonceMatches(JsonWebToken jwt, string expectedNonce)
    {
        if (string.IsNullOrEmpty(expectedNonce) || expectedNonce.Length > MaxNonceLength)
        {
            return false;
        }

        if (!jwt.TryGetPayloadValue<string>("nonce", out var actual) || string.IsNullOrEmpty(actual) || actual.Length > MaxNonceLength)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actual), Encoding.UTF8.GetBytes(expectedNonce));
    }
}
