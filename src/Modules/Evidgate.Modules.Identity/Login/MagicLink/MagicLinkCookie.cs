using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Identity.Login.MagicLink;

/// <summary>
/// The browser secret binding a challenge to the browser that requested it: <c>__Host-evidgate_magic</c>, a fresh
/// random 256-bit base64url value written by the request route and presented by the verify route, which always
/// deletes it. The value never reaches a log, a metric, a trace or a response body.
/// </summary>
internal static class MagicLinkCookie
{
    /// <summary>Cookie name; the <c>__Host-</c> prefix is part of the contract.</summary>
    internal const string Name = "__Host-evidgate_magic";

    /// <summary>Cookie and challenge lifetime, in seconds.</summary>
    internal const int LifetimeSeconds = 900;

    /// <summary>Writes the browser secret as the magic cookie of this response.</summary>
    /// <param name="context">The request the browser is answering.</param>
    /// <param name="value">The fresh base64url secret.</param>
    public static void Write(HttpContext context, string value)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrEmpty(value);

        context.Response.Cookies.Append(Name, value, Attributes(TimeSpan.FromSeconds(LifetimeSeconds)));
    }

    /// <summary>Deletes the cookie on every verify outcome, as the contract requires.</summary>
    /// <param name="context">The request the browser is answering.</param>
    public static void Delete(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.Response.Cookies.Delete(Name, Attributes(maxAge: null));
    }

    /// <summary>The one set of attributes both write and delete use, matching the invite-staging cookie.</summary>
    private static CookieOptions Attributes(TimeSpan? maxAge) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Lax,
        Path = "/",
        IsEssential = true,
        MaxAge = maxAge,
    };
}
