using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Serialization;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;

namespace Evidgate.Modules.Identity.Login.Oidc;

/// <summary>The token endpoint's coordinates and budgets, read from a provider's options.</summary>
/// <param name="TokenEndpoint">Token endpoint of the authorization-code exchange.</param>
/// <param name="ClientId">The client id.</param>
/// <param name="ClientSecret">The client secret; never logged.</param>
/// <param name="HttpTimeoutSeconds">One deadline for the send and the body read.</param>
/// <param name="MaxResponseBytes">Largest response body read.</param>
internal readonly record struct OidcExchangeSettings(
    string TokenEndpoint,
    string ClientId,
    string ClientSecret,
    int HttpTimeoutSeconds,
    int MaxResponseBytes);

/// <summary>Result of the code exchange: the <c>id_token</c>, or a typed failure and its closed log category.</summary>
/// <param name="IdToken">The compact ID token on success.</param>
/// <param name="Failure">The failure otherwise.</param>
/// <param name="Category">One of the <see cref="OidcLogCategory"/> values; never provider text.</param>
internal readonly record struct OidcExchangeResult(string? IdToken, LoginFailure? Failure, string Category);

/// <summary>The closed set of categories a provider logs a completion failure under.</summary>
internal static class OidcLogCategory
{
    /// <summary>The provider's credentials or endpoints are not configured.</summary>
    internal const string Unconfigured = "unconfigured";

    /// <summary>The token or the callback was refused.</summary>
    internal const string TokenInvalid = "token_invalid";

    /// <summary>The token endpoint answered 4xx (a rejected or reused code).</summary>
    internal const string TokenEndpointRejected = "token_endpoint_rejected";

    /// <summary>A timeout, transport error, 5xx, 429 or an unusable body.</summary>
    internal const string ProviderUnavailable = "provider_unavailable";

    /// <summary>The exchange produced an ID token.</summary>
    internal const string Verified = "verified";
}

/// <summary>
/// The authorization-code half every OIDC provider shares: the authorization URL (code flow, PKCE S256, state
/// and nonce) and the code exchange at the token endpoint. Failures are typed and carry no provider text: any
/// 4xx of the token endpoint (a rejected or reused code) is <see cref="LoginFailure.TokenInvalid"/>, while a
/// timeout, transport error, 5xx, 429, an oversized or non-JSON body is <see cref="LoginFailure.ProviderUnavailable"/>.
/// Nothing observed here — code, verifier, nonce, tokens, secret — is logged.
/// </summary>
internal static class OidcCodeExchange
{
    /// <summary>Largest authorization code accepted from the provider redirect.</summary>
    internal const int MaxCodeLength = 2048;

    /// <summary>Largest PKCE verifier accepted (RFC 7636 allows 43..128).</summary>
    internal const int MaxCodeVerifierLength = 128;

    /// <summary>Builds the authorization URL of the code flow. No network call.</summary>
    /// <param name="authorizationEndpoint">The provider's authorization endpoint.</param>
    /// <param name="clientId">The client id.</param>
    /// <param name="scope">The space-separated scopes.</param>
    /// <param name="request">State, nonce, PKCE challenge and the redirect URI.</param>
    internal static Uri BuildAuthorizationUrl(string authorizationEndpoint, string? clientId, string scope, LoginAuthorizationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrEmpty(request.State) || string.IsNullOrEmpty(request.Nonce) || string.IsNullOrEmpty(request.CodeChallenge))
        {
            throw new ArgumentException("state, nonce and code challenge are required to build an authorization URL", nameof(request));
        }

        var query = new StringBuilder()
            .Append("response_type=code")
            .Append("&client_id=").Append(Uri.EscapeDataString(clientId ?? string.Empty))
            .Append("&redirect_uri=").Append(Uri.EscapeDataString(request.RedirectUri.AbsoluteUri))
            .Append("&scope=").Append(Uri.EscapeDataString(scope))
            .Append("&state=").Append(Uri.EscapeDataString(request.State))
            .Append("&nonce=").Append(Uri.EscapeDataString(request.Nonce))
            .Append("&code_challenge=").Append(Uri.EscapeDataString(request.CodeChallenge))
            .Append("&code_challenge_method=S256");

        return new UriBuilder(new Uri(authorizationEndpoint, UriKind.Absolute)) { Query = query.ToString() }.Uri;
    }

    /// <summary>Posts the authorization code with the PKCE verifier and reads the <c>id_token</c> only.</summary>
    /// <param name="http">The typed client with its hard timeout, no redirects and the allow-list in front.</param>
    /// <param name="settings">Endpoint, credentials and budgets.</param>
    /// <param name="request">Code, PKCE verifier and redirect URI.</param>
    /// <param name="cancellationToken">Request abort.</param>
    internal static async Task<OidcExchangeResult> ExchangeAsync(
        HttpClient http,
        OidcExchangeSettings settings,
        LoginCallbackRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrEmpty(request.Code) || request.Code.Length > MaxCodeLength
            || string.IsNullOrEmpty(request.CodeVerifier) || request.CodeVerifier.Length > MaxCodeVerifierLength
            || !request.RedirectUri.IsAbsoluteUri)
        {
            return new OidcExchangeResult(null, LoginFailure.TokenInvalid, OidcLogCategory.TokenInvalid);
        }

        // One linked deadline for the send AND the body read: with ResponseHeadersRead the client's own
        // timeout stops at the headers, so a body that stalls after them would otherwise hold the request,
        // the pooled connection and the caller's slot until the client disconnects.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.HttpTimeoutSeconds));

        HttpResponseMessage response;
        try
        {
            // ResponseHeadersRead, not PostAsync: with PostAsync the whole provider body would be buffered
            // before MaxResponseBytes could be checked, so a huge or unbounded body would win. Here the body
            // is only read below, under the cap and under the same deadline.
            using var post = TokenRequest(settings, request.Code, request.CodeVerifier, request.RedirectUri);

            response = await http.SendAsync(post, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (OidcProviderFailure.IsUnavailable(ex, cancellationToken))
        {
            return Unavailable();
        }

        using (response)
        {
            try
            {
                return await ReadTokenResponseAsync(response, settings.MaxResponseBytes, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (OidcProviderFailure.IsUnavailable(ex, cancellationToken))
            {
                // The deadline above bounds this read too, so a stalled body lands here as unavailable
                // instead of hanging the callback or surfacing as a 500.
                return Unavailable();
            }
        }
    }

    /// <summary>
    /// The OAuth <c>error</c> code the token endpoint refused a code exchange with, or null when the answer is not
    /// a readable refusal (a success, a 429, a 5xx, another status or an unusable body). Nothing else of the body
    /// is read. Transport failures and the deadline surface to the caller.
    /// </summary>
    internal static async Task<string?> RefusalCodeAsync(
        HttpClient http,
        OidcExchangeSettings settings,
        string code,
        string codeVerifier,
        Uri redirectUri,
        CancellationToken deadline)
    {
        ArgumentNullException.ThrowIfNull(http);

        using var post = TokenRequest(settings, code, codeVerifier, redirectUri);
        using var response = await http
            .SendAsync(post, HttpCompletionOption.ResponseHeadersRead, deadline)
            .ConfigureAwait(false);
        if (response.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized))
        {
            return null;
        }

        var read = await BoundedHttpBody
            .ReadJsonAsync(response.Content, settings.MaxResponseBytes, requireObject: true, deadline)
            .ConfigureAwait(false);
        if (read.Status != BoundedBodyStatus.Ok)
        {
            return null;
        }

        using var document = read.Document!;
        return document.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String
            ? error.GetString()
            : null;
    }

    private static HttpRequestMessage TokenRequest(
        OidcExchangeSettings settings, string code, string codeVerifier, Uri redirectUri) =>
        new(HttpMethod.Post, new Uri(settings.TokenEndpoint, UriKind.Absolute))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirectUri.AbsoluteUri,
                ["client_id"] = settings.ClientId,
                ["client_secret"] = settings.ClientSecret,
                ["code_verifier"] = codeVerifier,
            }),
        };

    private static OidcExchangeResult Unavailable() =>
        new(null, LoginFailure.ProviderUnavailable, OidcLogCategory.ProviderUnavailable);

    private static async Task<OidcExchangeResult> ReadTokenResponseAsync(
        HttpResponseMessage response,
        int maxResponseBytes,
        CancellationToken bodyToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;

            // 429 is the provider protecting itself (unavailable, retry later); any other 4xx is the
            // provider refusing this code (invalid_grant, invalid_client, ...): a token failure.
            if (status == 429)
            {
                return Unavailable();
            }

            return status is >= 400 and < 500
                ? new OidcExchangeResult(null, LoginFailure.TokenInvalid, OidcLogCategory.TokenEndpointRejected)
                : Unavailable();
        }

        var read = await BoundedHttpBody.ReadJsonAsync(response.Content, maxResponseBytes, requireObject: true, bodyToken)
            .ConfigureAwait(false);

        return read.Status == BoundedBodyStatus.Ok ? ReadIdToken(read.Document!) : Unavailable();
    }

    /// <summary>Reads <c>id_token</c> from the token response; anything else in the body is ignored, never logged.</summary>
    private static OidcExchangeResult ReadIdToken(JsonDocument document)
    {
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("id_token", out var element)
                || element.ValueKind != JsonValueKind.String)
            {
                return Unavailable();
            }

            var idToken = element.GetString();

            return string.IsNullOrEmpty(idToken) || idToken.Length > OidcTokenVerifier.MaxTokenLength
                ? Unavailable()
                : new OidcExchangeResult(idToken, null, OidcLogCategory.Verified);
        }
    }
}
