using System.Text;
using Evidgate.Api.OperatorIngress;
using Evidgate.Modules.Identity.Operators;
using Microsoft.AspNetCore.StaticFiles;

namespace Evidgate.Api.Endpoints;

/// <summary>
/// Serves the built operator console under <c>/internal/operator/console</c>: anonymous entry on the operator
/// origin (the ingress middleware answers every other host 404 first), off the OpenAPI document. A path without a
/// locale folder is sent to the default locale; a file-shaped path is a file or a 404; any other path is a deep link
/// and gets that locale's document with a fresh nonce. Every answer carries the policy of the web build's template.
/// </summary>
internal static class OperatorConsoleEndpoints
{
    private const string NoStore = "no-store";
    private const string Immutable = "private, max-age=31536000, immutable";
    private const int HashLength = 8;

    private static readonly string[] GetAndHead = ["GET", "HEAD"];
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    /// <summary>Maps the console routes; resolving the console here logs its one start-up warning when it is absent.</summary>
    internal static void MapOperatorConsoleEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        _ = app.Services.GetRequiredService<OperatorConsole>();

        app.MapMethods(OperatorPaths.Console, GetAndHead, Serve).ExcludeFromDescription().AllowOperatorAnonymousEntry();
        app.MapMethods(OperatorPaths.Console + "/{**path}", GetAndHead, Serve).ExcludeFromDescription().AllowOperatorAnonymousEntry();
    }

    private static IResult Serve(HttpContext context, OperatorConsole console)
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        if (!console.IsPresent)
        {
            return Results.NotFound();
        }

        var nonce = OperatorConsole.NewNonce();
        headers.ContentSecurityPolicy = console.ContentSecurityPolicy(nonce);

        var path = context.Request.Path.Value ?? string.Empty;
        var rest = path.Length > OperatorPaths.Console.Length ? path[OperatorPaths.Console.Length..] : string.Empty;
        if (Segments(rest) is not { } segments)
        {
            return Results.NotFound();
        }

        var directory = rest.Length == 0 || rest[^1] == '/';
        if (segments.Length == 0 || !OperatorConsole.IsLocale(segments[0]))
        {
            return Results.Redirect(Location(OperatorConsole.DefaultLocale + (rest.Length == 0 ? "/" : rest), context));
        }

        var locale = segments[0];
        if (segments.Length == 1 && !directory)
        {
            return Results.Redirect(Location(locale + "/", context));
        }

        var file = segments[1..];
        if (file.Length == 0 || (file.Length == 1 && file[0] == OperatorConsole.IndexFile))
        {
            return Document(context, console, locale, nonce);
        }

        if (console.LocaleRoot(locale) is { } root && PhysicalFile(root, file) is { } physical)
        {
            return StaticFile(context, physical, file[^1]);
        }

        // A name with an extension is a file that is not there; anything else is a route of the single-page app.
        return directory || Path.GetExtension(file[^1]).Length == 0
            ? Document(context, console, locale, nonce)
            : Results.NotFound();
    }

    /// <summary>
    /// The non-empty segments of <paramref name="rest"/>, or null when one holds anything beyond letters, digits,
    /// <c>.</c>, <c>_</c> and <c>-</c>, is made of dots only, or an empty segment sits inside the path. A percent
    /// sign, backslash, colon or control character therefore never reaches the file system.
    /// </summary>
    private static string[]? Segments(string rest)
    {
        if (rest.Length == 0)
        {
            return [];
        }

        if (rest[0] != '/')
        {
            return null;
        }

        var parts = rest[1..].Split('/');
        var last = parts.Length - 1;
        for (var i = 0; i <= last; i++)
        {
            if (parts[i].Length == 0 ? i != last : !IsSafeSegment(parts[i]))
            {
                return null;
            }
        }

        return parts[last].Length == 0 ? parts[..last] : parts;
    }

    private static bool IsSafeSegment(string segment) =>
        segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') && segment.Any(c => c != '.');

    private static string? PhysicalFile(string localeRoot, string[] segments)
    {
        var full = Path.GetFullPath(Path.Combine([localeRoot, .. segments]));

        // Safe segments cannot climb out; the prefix test keeps that true if the segment rule ever loosens.
        return full.StartsWith(localeRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) && File.Exists(full)
            ? full
            : null;
    }

    private static string Location(string localePath, HttpContext context)
    {
        // Only a plain query travels: a byte outside printable ASCII would not be a legal header value.
        var query = context.Request.QueryString.Value;
        var keep = !string.IsNullOrEmpty(query) && query.All(c => c is > ' ' and < '\u007f');

        return OperatorPaths.Console + "/" + localePath + (keep ? query : string.Empty);
    }

    private static IResult Document(HttpContext context, OperatorConsole console, string locale, string nonce)
    {
        var html = console.Document(locale, nonce);
        if (html is null)
        {
            return Results.NotFound();
        }

        // The document carries this response's nonce, so no stored copy may be replayed.
        context.Response.Headers.CacheControl = NoStore;
        const string contentType = "text/html; charset=utf-8";
        if (!HttpMethods.IsHead(context.Request.Method))
        {
            return Results.Content(html, contentType);
        }

        context.Response.ContentType = contentType;
        context.Response.ContentLength = Encoding.UTF8.GetByteCount(html);

        return Results.Empty;
    }

    private static IResult StaticFile(HttpContext context, string physical, string name)
    {
        context.Response.Headers.CacheControl = IsHashed(name) ? Immutable : NoStore;

        return Results.File(
            physical,
            ContentTypes.TryGetContentType(name, out var contentType) ? contentType : "application/octet-stream");
    }

    /// <summary>
    /// True for a build output name that ends in the content hash (<c>main-JOOPAYKZ.js</c>, <c>chunk-CXulmY_Z.js</c>),
    /// not <c>theme-init.js</c>. Chunk hashes are base64url; a tail with no capital or digit reads as a word.
    /// </summary>
    private static bool IsHashed(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);

        if (stem.Length <= HashLength || stem[^(HashLength + 1)] != '-')
        {
            return false;
        }

        var hash = stem[^HashLength..];

        return hash.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
            && hash.Any(c => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c));
    }
}
