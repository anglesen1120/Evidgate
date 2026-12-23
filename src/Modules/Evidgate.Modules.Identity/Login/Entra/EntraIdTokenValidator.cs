using System.Text.Json;
using Evidgate.Modules.Identity.Login.Oidc;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Evidgate.Modules.Identity.Login.Entra;

/// <summary>
/// Verifies a Microsoft Entra ID token. On top of the shared checks (RS256 only, signature, audience,
/// lifetime, nonce) it states Entra's own rules: the token's <c>tid</c> must be a real organization tenant
/// (a GUID that is neither empty nor the personal-accounts tenant), its <c>iss</c> must be exactly the issuer
/// of that same tenant, and the signing key's own published <c>issuer</c> must name that tenant too — the
/// keys of the multi-tenant authority are shared by every tenant, so the key issuer is what binds a key to
/// the tenant that may use it. The identity is <c>{tid}:{oid}</c>; <c>sub</c>, <c>upn</c>,
/// <c>preferred_username</c> and <c>unique_name</c> are never read, because they are not stable or not
/// tenant-unique. An address is taken only when <c>xms_edov</c> is the JSON boolean <c>true</c>.
/// </summary>
/// <remarks>
/// Nothing this class observes (token, tid, oid, address) is logged; a refusal is a typed result.
/// </remarks>
internal sealed class EntraIdTokenValidator(IEntraJwksProvider keys, IOptions<EntraLoginOptions> options, TimeProvider clock)
{
    private readonly EntraLoginOptions _options = options.Value;
    private readonly OidcTokenVerifier _verifier = new(keys, clock);

    /// <summary>Verifies <paramref name="idToken"/> against <paramref name="expectedNonce"/>.</summary>
    /// <param name="idToken">The compact ID token the token endpoint returned.</param>
    /// <param name="expectedNonce">The nonce the start route stored; the token must echo it.</param>
    /// <param name="audience">The client id the attempt signed in with.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async ValueTask<LoginProviderResult> ValidateAsync(
        string idToken, string expectedNonce, string audience, CancellationToken cancellationToken)
    {
        var rules = new OidcTokenRules(audience, TimeSpan.FromSeconds(_options.ClockSkewSeconds), IssuerAccepted);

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
    /// The token's issuer is the v2.0 issuer of its own tenant and the key that signed it is bound to that
    /// tenant. A key that publishes no issuer is refused: nothing then ties it to the token's tenant.
    /// </summary>
    private static bool IssuerAccepted(JsonWebToken jwt, OidcSigningKey key)
    {
        if (!TryGetTenant(jwt, out var tenantId) || key.Issuer is not { } keyIssuer)
        {
            return false;
        }

        var expected = EntraEndpoints.IssuerOf(tenantId);

        // A templated key issuer names the token's tenant by substitution; a fixed one only by equality.
        var boundIssuer = keyIssuer.Replace(EntraEndpoints.TenantPlaceholder, tenantId.ToString("D"), StringComparison.Ordinal);

        return string.Equals(jwt.Issuer, expected, StringComparison.Ordinal)
               && string.Equals(boundIssuer, expected, StringComparison.Ordinal);
    }

    private static VerifiedIdentity? Extract(JsonWebToken jwt)
    {
        if (!TryGetTenant(jwt, out var tenantId) || !TryGetGuid(jwt, "oid", out var objectId))
        {
            return null;
        }

        var (email, verified) = VerifiedEmail(jwt);
        var displayName = OidcTokenVerifier.TryGetText(jwt, "name", OidcTokenVerifier.MaxDisplayNameLength, out var name) ? name : null;

        return new VerifiedIdentity(
            OidcLoginMetrics.Entra,
            $"{tenantId:D}:{objectId:D}",
            email,
            verified,
            displayName,
            HostedDomain: null,
            EntraTenantId: tenantId);
    }

    /// <summary>The <c>tid</c> claim as an organization tenant: a lower-case D-format GUID, not empty, not the personal-accounts tenant.</summary>
    private static bool TryGetTenant(JsonWebToken jwt, out Guid tenantId) =>
        TryGetGuid(jwt, "tid", out tenantId) && tenantId != EntraEndpoints.PersonalAccountsTenantId;

    private static bool TryGetGuid(JsonWebToken jwt, string claim, out Guid value)
    {
        value = Guid.Empty;

        return OidcTokenVerifier.TryGetText(jwt, claim, 36, out var text)
               && Guid.TryParseExact(text, "D", out value)
               && value != Guid.Empty;
    }

    /// <summary>
    /// The address, only when <c>xms_edov</c> is the JSON boolean <c>true</c> (the one encoding Microsoft
    /// documents). Anything else — absent, false, the string "true", a number — means no verified address,
    /// and the identity then signs in by tenant and object only.
    /// </summary>
    private static (string? Email, bool Verified) VerifiedEmail(JsonWebToken jwt)
    {
        if (!IsBooleanTrue(jwt, "xms_edov")
            || !OidcTokenVerifier.TryGetText(jwt, "email", OidcTokenVerifier.MaxEmailLength, out var email))
        {
            return (null, false);
        }

        return (email, true);
    }

    /// <summary>True only when the payload member is the JSON literal <c>true</c>; the typed accessor would coerce a string, so the raw payload is read.</summary>
    private static bool IsBooleanTrue(JsonWebToken jwt, string claim)
    {
        try
        {
            using var payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(jwt.EncodedPayload));

            return payload.RootElement.ValueKind == JsonValueKind.Object
                   && payload.RootElement.TryGetProperty(claim, out var element)
                   && element.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            return false;
        }
    }
}
