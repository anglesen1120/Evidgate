using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Headers;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>
/// Turns a refused browser sign-in into a redirect to the console's sign-in page. The reason is one of a fixed
/// list chosen from the refusal's class; nothing the provider, the account or an exception said travels in the
/// address.
/// </summary>
internal static class OperatorConsoleRefusal
{
    internal const string Refused = "refused";
    internal const string Attempt = "attempt";
    internal const string Unavailable = "unavailable";
    internal const string Throttled = "throttled";
    internal const string Closed = "closed";

    /// <summary>The most a <c>wait</c> may say, so a corrupt header cannot print a nonsense countdown.</summary>
    private const int MaxWaitSeconds = 86_400;

    /// <summary>
    /// The sign-in page address for <paramref name="result"/>, or null when the answer stays what it is today: the
    /// attempt succeeded, the console is not served, or the caller is not a browser navigation.
    /// </summary>
    internal static string? Location(OperatorConsole console, HttpContext context, Result result)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(result);

        if (result.Error is not { } error || !console.IsPresent || !IsNavigation(context.Request))
        {
            return null;
        }

        var reason = ReasonOf(error);
        var returnUrl = ReturnOf(context);
        var location = $"{OperatorPaths.Console}/{LocaleOf(context.Request, returnUrl)}/sign-in?reason={reason}";
        if (reason == Throttled
            && int.TryParse(context.Response.Headers.RetryAfter.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var wait)
            && wait is > 0 and <= MaxWaitSeconds)
        {
            location += "&wait=" + wait.ToString(CultureInfo.InvariantCulture);
        }

        if (returnUrl is not null)
        {
            location += "&returnUrl=" + Uri.EscapeDataString(returnUrl);
        }

        context.Response.Headers.Remove(HeaderNames.RetryAfter);

        return location;
    }

    /// <summary>
    /// A browser navigation: <c>Sec-Fetch-Mode: navigate</c>, or no such header and an <c>Accept</c> that names
    /// HTML. A script call that sets another mode keeps the JSON answer.
    /// </summary>
    internal static bool IsNavigation(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Headers.TryGetValue("Sec-Fetch-Mode", out var mode))
        {
            return string.Equals(mode.ToString(), "navigate", StringComparison.OrdinalIgnoreCase);
        }

        return request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The allow-listed reason of one sign-in refusal.</summary>
    internal static string ReasonOf(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);

        return error.Status switch
        {
            StatusCodes.Status429TooManyRequests => Throttled,
            >= 500 => Unavailable,
            StatusCodes.Status403Forbidden => error.Details?.Any(detail => detail.Path == OperatorSignIn.AssurancePointer) == true
                ? Closed
                : Refused,
            _ => Attempt,
        };
    }

    /// <summary>
    /// The console page the refused attempt was for: the protected pending value on the callback, else the start
    /// request's own parameter. The console home is what "nothing asked" resolves to, so it is not repeated.
    /// </summary>
    private static string? ReturnOf(HttpContext context)
    {
        var asked = context.Items.TryGetValue(OperatorSignIn.PendingReturnKey, out var pending)
            && pending is string { } kept
            && kept != OperatorPaths.ConsoleHome
                ? kept
                : context.Request.Query["returnUrl"].ToString();

        return OperatorPaths.IsConsoleReturn(asked) ? asked : null;
    }

    /// <summary>The locale of the asked page; else the browser's first supported language; else the default.</summary>
    private static string LocaleOf(HttpRequest request, string? returnUrl)
    {
        foreach (var locale in OperatorConsole.Locales)
        {
            if (returnUrl?.StartsWith(OperatorPaths.ConsoleHome + locale + "/", StringComparison.Ordinal) == true)
            {
                return locale;
            }
        }

        foreach (var language in new RequestHeaders(request.Headers).AcceptLanguage.OrderByDescending(item => item.Quality ?? 1.0))
        {
            var tag = language.Value.Value ?? string.Empty;
            foreach (var locale in OperatorConsole.Locales)
            {
                if (tag.Equals(locale, StringComparison.OrdinalIgnoreCase)
                    || tag.StartsWith(locale + "-", StringComparison.OrdinalIgnoreCase))
                {
                    return locale;
                }
            }
        }

        return OperatorConsole.DefaultLocale;
    }
}
