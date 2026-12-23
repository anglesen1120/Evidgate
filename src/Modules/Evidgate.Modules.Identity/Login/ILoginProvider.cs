using Evidgate.Modules.Identity.Login.Settings;

namespace Evidgate.Modules.Identity.Login;

/// <summary>
/// One federated login provider (Google, Microsoft Entra ID; both OIDC). The
/// start/callback routes (<see cref="Evidgate.Modules.Identity.Endpoints.LoginEndpoints"/>) own the cookie, state, PKCE and redirect
/// mechanics; a provider owns only what is provider-specific: the authorization URL, the code
/// exchange and the verification of what the provider returns. Every outbound call a provider makes
/// happens in <see cref="CompleteAsync"/>, which the callback invokes BEFORE any database
/// transaction is opened (P5).
/// </summary>
internal interface ILoginProvider
{
    /// <summary>Route value of the provider (<c>google</c>, <c>entra</c>); lower case.</summary>
    string Name { get; }

    /// <summary>
    /// What a provider with no usable client answers. When true it is invisible: its routes answer exactly like an
    /// unknown provider (404 <c>not_found</c>). When false (Google) they answer 503 <c>unavailable</c>. It is
    /// never listed either way.
    /// </summary>
    bool HiddenWithoutClient => false;

    /// <summary>Whether the deployment's endpoints allow a sign-in at all, whatever client is in force.</summary>
    bool HasEndpoints => true;

    /// <summary>The platform settings group in which staff can publish this provider's client, if any.</summary>
    string? SettingsGroup => null;

    /// <summary>The client the deployment's own configuration gives, or null. It applies until staff publish a secret.</summary>
    LoginClient? DeploymentClient { get; }

    /// <summary>Builds the provider's authorization URL for the start redirect. No network call.</summary>
    /// <param name="request">State, nonce, PKCE challenge, the redirect URI registered at the provider and the client id.</param>
    Uri BuildAuthorizationUrl(LoginAuthorizationRequest request);

    /// <summary>
    /// Exchanges the authorization code (with the PKCE verifier), verifies what the provider returns and yields
    /// the identity or a typed failure. Never throws for a provider failure; honours <paramref name="cancellationToken"/>.
    /// </summary>
    /// <param name="request">Code, PKCE verifier, the nonce the start route stored and the redirect URI.</param>
    /// <param name="cancellationToken">Request abort.</param>
    Task<LoginProviderResult> CompleteAsync(LoginCallbackRequest request, CancellationToken cancellationToken);
}

/// <summary>Inputs of <see cref="ILoginProvider.BuildAuthorizationUrl"/>.</summary>
/// <param name="State">Opaque anti-CSRF value, one use.</param>
/// <param name="Nonce">Value the ID token must echo (OIDC providers).</param>
/// <param name="CodeChallenge">PKCE S256 challenge of the verifier kept in the state cookie.</param>
/// <param name="RedirectUri">Absolute callback URI of the platform.</param>
/// <param name="ClientId">The client this attempt signs in with.</param>
internal sealed record LoginAuthorizationRequest(
    string State, string Nonce, string CodeChallenge, Uri RedirectUri, string ClientId);

/// <summary>Inputs of <see cref="ILoginProvider.CompleteAsync"/>.</summary>
/// <param name="Code">Authorization code from the provider redirect.</param>
/// <param name="CodeVerifier">PKCE verifier from the state cookie.</param>
/// <param name="Nonce">Nonce from the state cookie, which the ID token must carry.</param>
/// <param name="RedirectUri">The same redirect URI used at start.</param>
/// <param name="Client">The client the attempt started with, which also the ID token's audience must be.</param>
internal sealed record LoginCallbackRequest(
    string Code, string CodeVerifier, string Nonce, Uri RedirectUri, LoginClient Client);

/// <summary>A provider-verified identity. <c>(Provider, Subject)</c> is the only identity key (D3).</summary>
/// <param name="Provider">Provider name, lower case.</param>
/// <param name="Subject">Provider subject (Google <c>sub</c>; Entra <c>{tid}:{oid}</c>).</param>
/// <param name="Email">
/// Email at the provider, only ever bound when <paramref name="EmailVerified"/> is true. Null when the provider
/// did not verify an address (an Entra identity without a verified e-mail): such an identity signs in and links
/// by <c>(Provider, Subject)</c> alone and binds no invitation.
/// </param>
/// <param name="EmailVerified">Provider-asserted verification of <paramref name="Email"/>; false whenever it is null.</param>
/// <param name="DisplayName">Optional display name.</param>
/// <param name="HostedDomain">
/// The hosted domain the provider asserted for this identity, ASCII lower-cased and trimmed: Google's
/// <c>hd</c> claim of the ID token, taken AFTER the token's signature, issuer, audience, lifetime and nonce
/// were verified, and never from userinfo or a query value. Null when the provider asserted none, when the
/// claim is not a string, or when it is longer than 253 characters (a DNS name's maximum).
/// </param>
/// <param name="EntraTenantId">
/// The Microsoft Entra tenant (<c>tid</c>) the identity signed in from, taken from the verified ID token. Set
/// only by Entra; null for every other provider. It is what an organization's Entra tenant allow list is
/// matched against, never an e-mail domain.
/// </param>
internal sealed record VerifiedIdentity(
    string Provider,
    string Subject,
    string? Email,
    bool EmailVerified,
    string? DisplayName,
    string? HostedDomain = null,
    Guid? EntraTenantId = null);

/// <summary>Why a provider completion failed. The callback maps these; none carries provider text.</summary>
internal enum LoginFailure
{
    /// <summary>Bad signature, issuer, audience, expiry, nbf, nonce, unknown kid, unverified email, rejected code: 401 <c>token_invalid</c>.</summary>
    TokenInvalid,

    /// <summary>Timeout, transport error, 5xx or unusable JWKS/discovery: 503 <c>unavailable</c> with <c>Retry-After</c>.</summary>
    ProviderUnavailable,
}

/// <summary>Outcome of <see cref="ILoginProvider.CompleteAsync"/>: exactly one of the two members is set.</summary>
/// <param name="Identity">The verified identity on success.</param>
/// <param name="Failure">The failure otherwise.</param>
internal readonly record struct LoginProviderResult(VerifiedIdentity? Identity, LoginFailure? Failure)
{
    /// <summary>A success.</summary>
    public static LoginProviderResult Ok(VerifiedIdentity identity) => new(identity, null);

    /// <summary>A failure.</summary>
    public static LoginProviderResult Fail(LoginFailure failure) => new(null, failure);
}
