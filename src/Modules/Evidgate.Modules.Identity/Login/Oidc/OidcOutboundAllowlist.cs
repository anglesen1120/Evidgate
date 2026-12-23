namespace Evidgate.Modules.Identity.Login.Oidc;

/// <summary>The https-only, default-port, no-userinfo host rule every provider's outbound allow-list applies.</summary>
internal static class OidcOutboundAllowlist
{
    /// <summary>True when <paramref name="uri"/> is https, carries no userinfo, keeps the default port and targets one of <paramref name="hosts"/>.</summary>
    /// <param name="uri">The endpoint to check.</param>
    /// <param name="hosts">The provider's allowed host names.</param>
    internal static bool IsAllowed(Uri uri, string[] hosts)
        => uri is { IsAbsoluteUri: true }
           && uri.Scheme == Uri.UriSchemeHttps
           && string.IsNullOrEmpty(uri.UserInfo)
           && uri.IsDefaultPort
           && Array.Exists(hosts, host => string.Equals(host, uri.Host, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The outbound allow-list as a last line of defence in front of the primary handler: a request whose URI
/// left the allow-list is never sent, whatever built it. Redirects are refused by the primary handler itself
/// (<c>AllowAutoRedirect = false</c>), so a 3xx can never move a call to another host.
/// </summary>
/// <param name="hosts">The provider's allowed host names.</param>
internal abstract class OidcOutboundAllowlistHandler(string[] hosts) : DelegatingHandler
{
    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.RequestUri is not { } uri || !OidcOutboundAllowlist.IsAllowed(uri, hosts))
        {
            // The message names no host and no value: a URI can carry a code, a token or a client id.
            throw new InvalidOperationException("the OIDC client may only call the allowlisted endpoints over https");
        }

        return base.SendAsync(request, cancellationToken);
    }
}
