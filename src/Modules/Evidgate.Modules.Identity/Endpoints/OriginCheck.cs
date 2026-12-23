using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Linking;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Modules.Identity.Endpoints;

/// <summary>
/// The one origin check of the pre-tenant browser routes: a request that names an <c>Origin</c> other than this
/// deployment's public origin is refused 403 <c>forbidden</c>, and any <c>Origin</c> at all is refused when no
/// public base URL is configured (fail closed). Defence in depth on top of <c>SameSite=Lax</c>.
/// </summary>
internal static class OriginCheck
{
    /// <summary>The refusal for a foreign or unusable <c>Origin</c>, or null when the request may continue.</summary>
    /// <param name="context">The request.</param>
    /// <param name="options">The bound login options (the browser-facing base URL).</param>
    public static Error? Refused(HttpContext context, LoginOptions options)
    {
        if (!context.Request.Headers.TryGetValue(HeaderNames.Origin, out var values) || values.Count == 0)
        {
            // A same-origin navigation and every non-browser client send no Origin; SameSite=Lax already
            // keeps the cookie off a cross-site request.
            return null;
        }

        var presented = values[0];
        if (string.IsNullOrEmpty(presented)
            || string.Equals(presented, "null", StringComparison.Ordinal)
            || !Uri.TryCreate(presented, UriKind.Absolute, out var origin)
            || PublicBaseUri(options) is not { } expected
            || !SameOrigin(origin, expected))
        {
            return LinkErrors.ForeignOrigin;
        }

        return null;
    }

    /// <summary>The deployment's browser-facing base URL, or null when it is absent or unusable.</summary>
    /// <param name="options">The bound login options.</param>
    public static Uri? PublicBaseUri(LoginOptions options) =>
        Uri.TryCreate(options.PublicBaseUrl, UriKind.Absolute, out var uri) && uri.IsAbsoluteUri ? uri : null;

    /// <summary>Scheme, host and port equality (the three parts an origin is; the path never belongs to it).</summary>
    private static bool SameOrigin(Uri left, Uri right) =>
        string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.Host, right.Host, StringComparison.OrdinalIgnoreCase)
        && left.Port == right.Port;
}
