using System.Text.Json;
using Evidgate.Modules.Identity.Login.Oidc;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Evidgate.Modules.Identity.Login.Google;

/// <summary>
/// Verifies a Google ID token: RS256 only (an <c>alg</c> of <c>none</c> or HS256 is
/// never accepted, which closes algorithm confusion), the signature against the issuer's JWKS, the
/// configured issuer plus the other spelling of the same host (Google publishes both), the audience (with
/// <c>azp</c> when <c>aud</c> has several entries), the lifetime with the configured skew, the nonce in
/// constant time, and the subject, email and <c>email_verified</c> claims the identity needs. A false or
/// missing <c>email_verified</c> never yields an identity (D3/T6).
/// </summary>
/// <remarks>
/// No failure carries provider text: the result is a typed <see cref="LoginProviderResult"/> whose
/// failure the callback maps to 401 <c>token_invalid</c> or 503 <c>unavailable</c>. Nothing this class
/// observes (token, nonce, subject, email, key id) is logged.
/// </remarks>
internal sealed class GoogleIdTokenValidator(IGoogleJwksProvider keys, IOptions<GoogleLoginOptions> options, TimeProvider clock)
{
    /// <summary>
    /// Largest hosted domain (<c>hd</c>) accepted: a DNS name is at most 253 characters. A longer claim is
    /// dropped (never truncated: half a domain is a different domain) and leaves the identity with no hosted
    /// domain, which the domain gate treats as "none asserted".
    /// </summary>
    internal const int MaxHostedDomainLength = 253;

    private readonly GoogleLoginOptions _options = options.Value;

    /// <summary>The accepted <c>iss</c> values, derived once from <see cref="GoogleLoginOptions.Issuer"/>.</summary>
    private readonly string[] _issuerSpellings = IssuerSpellings(options.Value.Issuer);

    private readonly OidcTokenVerifier _verifier = new(keys, clock);

    /// <summary>Verifies <paramref name="idToken"/> against <paramref name="expectedNonce"/>.</summary>
    /// <param name="idToken">The compact ID token the token endpoint returned.</param>
    /// <param name="expectedNonce">The nonce the start route stored; the token must echo it.</param>
    /// <param name="audience">The client id the attempt signed in with.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async ValueTask<LoginProviderResult> ValidateAsync(
        string idToken, string expectedNonce, string audience, CancellationToken cancellationToken)
    {
        // The configured issuer and the other spelling of the same host: the option decides which form is
        // canonical, and the boot validator keeps it inside GoogleEndpoints.IssuerAliases.
        var rules = new OidcTokenRules(
            audience,
            TimeSpan.FromSeconds(_options.ClockSkewSeconds),
            (jwt, _) => Array.Exists(_issuerSpellings, spelling => string.Equals(spelling, jwt.Issuer, StringComparison.Ordinal)));

        var verified = await _verifier.VerifyAsync(idToken, expectedNonce, rules, cancellationToken).ConfigureAwait(false);
        if (verified.Failure is { } failure)
        {
            return LoginProviderResult.Fail(failure);
        }

        return Extract(verified.Token!) is { } identity
            ? LoginProviderResult.Ok(identity)
            : LoginProviderResult.Fail(LoginFailure.TokenInvalid);
    }

    /// <summary>
    /// Every <c>iss</c> an ID token may carry: the configured issuer plus the other spelling of the same
    /// host, because Google publishes both the <c>https://</c> URL and the bare host form. A blank
    /// configuration accepts no issuer at all, which fails closed.
    /// </summary>
    /// <param name="configuredIssuer">The configured <see cref="GoogleLoginOptions.Issuer"/>.</param>
    private static string[] IssuerSpellings(string? configuredIssuer)
    {
        var configured = configuredIssuer?.Trim();
        if (string.IsNullOrEmpty(configured))
        {
            return [];
        }

        const string scheme = "https://";

        if (configured.StartsWith(scheme, StringComparison.Ordinal))
        {
            var bare = configured[scheme.Length..].TrimEnd('/');

            return bare.Length == 0 ? [configured] : [configured, bare];
        }

        // An absolute address of another scheme is not Google's at all: only the value itself.
        return configured.Contains("://", StringComparison.Ordinal) ? [configured] : [configured, scheme + configured.TrimEnd('/')];
    }

    private static VerifiedIdentity? Extract(JsonWebToken jwt)
    {
        if (!EmailIsVerified(jwt))
        {
            return null;
        }

        if (!OidcTokenVerifier.TryGetText(jwt, "sub", OidcTokenVerifier.MaxSubjectLength, out var subject)
            || !OidcTokenVerifier.TryGetText(jwt, "email", OidcTokenVerifier.MaxEmailLength, out var email))
        {
            return null;
        }

        var displayName = OidcTokenVerifier.TryGetText(jwt, "name", OidcTokenVerifier.MaxDisplayNameLength, out var name) ? name : null;

        // `hd` is read only here, from a token whose signature, issuer, audience, lifetime and
        // nonce are already verified, never from a userinfo response or a query value.
        return new VerifiedIdentity(
            OidcLoginMetrics.Google,
            subject,
            email,
            EmailVerified: true,
            displayName,
            HostedDomain(jwt));
    }

    /// <summary>
    /// Google's <c>hd</c> claim as the identity's hosted domain: trimmed and ASCII lower-cased, or null when
    /// the claim is absent, empty, not a string, or longer than <see cref="MaxHostedDomainLength"/>. Only the
    /// string form is a domain; a number or an object is never coerced into one.
    /// </summary>
    /// <param name="jwt">The verified ID token.</param>
    private static string? HostedDomain(JsonWebToken jwt)
    {
        if (!jwt.TryGetPayloadValue<object>("hd", out var value))
        {
            return null;
        }

        var text = value switch
        {
            string found => found,
            JsonElement element when element.ValueKind == JsonValueKind.String => element.GetString(),
            _ => null,
        };

        if (text is null)
        {
            return null;
        }

        var normalised = text.Trim().ToLowerInvariant();

        return normalised.Length is 0 or > MaxHostedDomainLength ? null : normalised;
    }

    /// <summary>
    /// Google sends <c>email_verified</c> as a JSON boolean today and has sent the string form before;
    /// only <c>true</c> or <c>"true"</c> counts. Anything else — <c>false</c>, <c>"false"</c>, a number,
    /// a missing claim — is unverified (D3/T6).
    /// </summary>
    private static bool EmailIsVerified(JsonWebToken jwt)
    {
        // Read untyped: the typed JsonElement read returned false for valid Google claims.
        if (!jwt.TryGetPayloadValue<object>("email_verified", out var value))
        {
            return false;
        }

        return value switch
        {
            bool verified => verified,
            string text => string.Equals(text, "true", StringComparison.OrdinalIgnoreCase),
            JsonElement element => element.ValueKind == JsonValueKind.True
                || (element.ValueKind == JsonValueKind.String && string.Equals(element.GetString(), "true", StringComparison.OrdinalIgnoreCase)),
            _ => false,
        };
    }
}
