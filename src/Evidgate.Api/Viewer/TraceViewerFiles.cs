using System.Collections.Frozen;
using System.Reflection;

namespace Evidgate.Api.Viewer;

/// <summary>
/// The pinned Playwright trace viewer, embedded as its package built it, and our <c>trace-sw.js</c> where its pages
/// look for the worker. The project file lists the files; that list is all the viewer host answers. A build made
/// without the npm packages embeds none.
/// </summary>
internal static class TraceViewerFiles
{
    private const string Prefix = "trace-viewer";

    /// <summary>The page that loads a trace.</summary>
    internal const string Page = "/index.html";

    private static readonly Assembly Source = typeof(TraceViewerFiles).Assembly;

    private static readonly FrozenDictionary<string, string> ByPath = Source.GetManifestResourceNames()
        .Where(name => name.StartsWith(Prefix + "/", StringComparison.Ordinal))
        .ToFrozenDictionary(name => name[Prefix.Length..], StringComparer.Ordinal);

    internal static bool Present => ByPath.ContainsKey(Page);

    internal static IEnumerable<string> Paths => ByPath.Keys;

    /// <summary>The file of exactly this path, or null. The stream reads the assembly image, without a copy.</summary>
    internal static (Stream Content, string ContentType)? Open(string path) =>
        ByPath.TryGetValue(path, out var name)
            ? (Source.GetManifestResourceStream(name)!, ContentTypeOf(path))
            : null;

    private static string ContentTypeOf(string path) => Path.GetExtension(path) switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".ttf" => "font/ttf",
        ".svg" => "image/svg+xml",
        ".webmanifest" => "application/manifest+json",
        _ => "text/plain; charset=utf-8",
    };
}
