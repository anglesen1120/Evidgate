using Evidgate.Modules.Identity.Login.Oidc;
using Evidgate.Modules.Identity.Login.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Login.Google;

/// <summary>
/// The Google half of federated login: an OIDC authorization-code flow with PKCE. The
/// start route gets the authorization URL, the callback hands the code here, and this class exchanges it
/// at the token endpoint and verifies the ID token against the issuer's JWKS.
/// </summary>
/// <remarks>
/// <para>
/// Every outbound call happens in <see cref="CompleteAsync"/>, which the callback runs BEFORE any
/// database transaction is opened (P5). The class takes no database dependency at all, so it cannot
/// join one by accident.
/// </para>
/// <para>
/// Failures are typed and carry no provider text: any 4xx of the token endpoint (a rejected or reused
/// code) is <see cref="LoginFailure.TokenInvalid"/>, while a timeout, transport error, 5xx, 429, an
/// oversized or non-JSON body or an unusable JWKS is <see cref="LoginFailure.ProviderUnavailable"/>.
/// Nothing observed here — code, verifier, nonce, tokens, secret, email or subject — is logged.
/// </para>
/// <para>
/// The typed client it is constructed with has a hard timeout, no redirect following and the fixed S4
/// allowlist in front of it, and its authorization code is single-use, so the token POST is never
/// retried (the JWKS GET is the only retried call). The exchange also bounds the response body itself:
/// the client timeout stops at the headers, so the code reads the body under a deadline of its own and a
/// body that stalls after the headers is <see cref="LoginFailure.ProviderUnavailable"/>, never a hang.
/// </para>
/// </remarks>
internal sealed partial class GoogleLoginProvider(
    HttpClient http,
    GoogleIdTokenValidator validator,
    IOptions<GoogleLoginOptions> options,
    ILogger<GoogleLoginProvider> logger) : ILoginProvider
{
    /// <summary>Route value of this provider.</summary>
    internal const string ProviderName = "google";

    /// <summary>Scopes the flow asks for: the subject, a verified email and a display name.</summary>
    private const string Scope = "openid email profile";

    private readonly GoogleLoginOptions _options = options.Value;

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <inheritdoc />
    /// <remarks>
    /// A blank endpoint would make the URLs built from it invalid, so the routes answer 503 <c>unavailable</c>
    /// instead of failing the request with a 500.
    /// </remarks>
    public bool HasEndpoints =>
        Configured(_options.Issuer)
        && Configured(_options.AuthorizationEndpoint)
        && Configured(_options.TokenEndpoint)
        && Configured(_options.JwksUri);

    /// <inheritdoc />
    public string? SettingsGroup => SignInSettings.GoogleGroup;

    /// <inheritdoc />
    public LoginClient? DeploymentClient => LoginClient.FromDeployment(_options.ClientId, _options.ClientSecret);

    private static bool Configured(string? value) => !string.IsNullOrWhiteSpace(value);

    /// <inheritdoc />
    public Uri BuildAuthorizationUrl(LoginAuthorizationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return OidcCodeExchange.BuildAuthorizationUrl(_options.AuthorizationEndpoint, request.ClientId, Scope, request);
    }

    /// <inheritdoc />
    public async Task<LoginProviderResult> CompleteAsync(LoginCallbackRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!HasEndpoints)
        {
            LogCompletionFailed(OidcLogCategory.Unconfigured);

            return LoginProviderResult.Fail(LoginFailure.ProviderUnavailable);
        }

        var exchange = await OidcCodeExchange
            .ExchangeAsync(
                http,
                new OidcExchangeSettings(
                    _options.TokenEndpoint, request.Client.ClientId, request.Client.ClientSecret, _options.HttpTimeoutSeconds, _options.MaxResponseBytes),
                request,
                cancellationToken)
            .ConfigureAwait(false);

        if (exchange.Failure is { } exchangeFailure)
        {
            LogCompletionFailed(exchange.Category);

            return LoginProviderResult.Fail(exchangeFailure);
        }

        var result = await validator
            .ValidateAsync(exchange.IdToken!, request.Nonce, request.Client.ClientId, cancellationToken)
            .ConfigureAwait(false);
        if (result.Failure is { } verificationFailure)
        {
            LogCompletionFailed(
                verificationFailure == LoginFailure.ProviderUnavailable ? OidcLogCategory.ProviderUnavailable : OidcLogCategory.TokenInvalid);
        }

        return result;
    }

    [LoggerMessage(
        EventId = 2431,
        Level = LogLevel.Warning,
        Message = "Google login completion failed: {Category}")]
    private partial void LogCompletionFailed(string category);
}
