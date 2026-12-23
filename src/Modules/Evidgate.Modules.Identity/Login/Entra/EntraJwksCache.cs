using Evidgate.Modules.Identity.Login.Oidc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Login.Entra;

/// <summary>Source of Entra's ID-token signing keys; a distinct type so the container holds Google's and Entra's side by side.</summary>
internal interface IEntraJwksProvider : IOidcKeyProvider;

/// <summary>Entra's JWKS cache: the shared cache bound to <see cref="EntraLoginOptions"/>.</summary>
internal sealed class HttpEntraJwksCache(
    HttpClient http,
    IOptions<EntraLoginOptions> options,
    TimeProvider clock,
    ILogger<HttpEntraJwksCache> logger)
    : OidcJwksCache(http, Settings(options.Value), clock, logger), IEntraJwksProvider
{
    private static OidcJwksSettings Settings(EntraLoginOptions options) => new(
        OidcLoginMetrics.Entra,
        options.JwksUri,
        options.JwksTtlSeconds,
        options.JwksMinRefreshSeconds,
        options.HttpTimeoutSeconds,
        options.MaxResponseBytes);
}
