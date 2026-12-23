using Evidgate.Modules.Identity.Login.Oidc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Login.Google;

/// <summary>Source of Google's ID-token signing keys; a distinct type so the container can hold Google's and Entra's side by side.</summary>
internal interface IGoogleJwksProvider : IOidcKeyProvider;

/// <summary>Google's JWKS cache: the shared cache bound to <see cref="GoogleLoginOptions"/>.</summary>
internal sealed class HttpGoogleJwksCache(
    HttpClient http,
    IOptions<GoogleLoginOptions> options,
    TimeProvider clock,
    ILogger<HttpGoogleJwksCache> logger)
    : OidcJwksCache(http, Settings(options.Value), clock, logger), IGoogleJwksProvider
{
    private static OidcJwksSettings Settings(GoogleLoginOptions options) => new(
        OidcLoginMetrics.Google,
        options.JwksUri,
        options.JwksTtlSeconds,
        options.JwksMinRefreshSeconds,
        options.HttpTimeoutSeconds,
        options.MaxResponseBytes);
}
