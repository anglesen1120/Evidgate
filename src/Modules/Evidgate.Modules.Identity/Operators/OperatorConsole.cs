using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>
/// The built operator console on disk: one folder per locale and <c>csp-template.txt</c>, the one-line header value
/// the web build wrote with <c>{nonce}</c> where the per-response nonce goes. The server keeps no directive of its
/// own. The console counts as present only when both locale documents and a usable template exist; otherwise it is
/// absent for the life of the process, one warning is logged, and every console path answers 404.
/// </summary>
internal sealed partial class OperatorConsole
{
    /// <summary>The directory used when the option names none, relative to the content root.</summary>
    internal const string DefaultDirectory = "operator-console";

    /// <summary>The locale a path without one is sent to; the review stack's web server does the same.</summary>
    internal const string DefaultLocale = "vi";

    /// <summary>The placeholder the web build leaves in <c>index.html</c> for the response nonce.</summary>
    internal const string NoncePlaceholder = "__CSP_NONCE__";

    internal const string IndexFile = "index.html";

    private const string TemplateFile = "csp-template.txt";

    private const string NonceToken = "{nonce}";

    private const string NoFramingDirective = "frame-ancestors 'none'";

    private static readonly string[] Supported = ["en", DefaultLocale];

    private readonly string? _root;
    private readonly string? _template;
    private readonly Dictionary<string, string> _documents = new(StringComparer.Ordinal);

    public OperatorConsole(IOptions<OperatorAuthOptions> options, IHostEnvironment environment, ILogger<OperatorConsole> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(logger);

        var problem = TryLoad(options.Value.ConsoleDirectory, environment.ContentRootPath, out _root, out _template);
        if (problem is not null)
        {
            _root = null;
            _template = null;
            _documents.Clear();
            LogNotServed(logger, problem);
        }
    }

    /// <summary>The locale folders the console is built for.</summary>
    internal static IReadOnlyList<string> Locales => Supported;

    /// <summary>True for one of the console's locale folder names, exact case.</summary>
    internal static bool IsLocale(string segment) => Array.IndexOf(Supported, segment) >= 0;

    /// <summary>True when both locale documents and the CSP template were found at start.</summary>
    internal bool IsPresent => _root is not null;

    /// <summary>The folder of <paramref name="locale"/>, or null when the console is absent or the locale unknown.</summary>
    internal string? LocaleRoot(string locale) =>
        _root is not null && Array.IndexOf(Supported, locale) >= 0 ? Path.Combine(_root, locale) : null;

    /// <summary>A fresh nonce: 128 random bits in base64, as the web build's own preview server writes it.</summary>
    internal static string NewNonce() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));

    /// <summary>The template with <paramref name="nonce"/> written in; throws when the console is absent.</summary>
    internal string ContentSecurityPolicy(string nonce) =>
        (_template ?? throw new InvalidOperationException("the operator console is not served"))
            .Replace(NonceToken, nonce, StringComparison.Ordinal);

    /// <summary>The locale's document with <paramref name="nonce"/> in place of the placeholder; null when absent.</summary>
    internal string? Document(string locale, string nonce) =>
        _documents.TryGetValue(locale, out var html) ? html.Replace(NoncePlaceholder, nonce, StringComparison.Ordinal) : null;

    [LoggerMessage(
        EventId = 2480,
        Level = LogLevel.Warning,
        Message = "The operator console is not served: {Problem}")]
    private static partial void LogNotServed(ILogger logger, string problem);

    private string? TryLoad(string? directory, string contentRoot, out string? root, out string? template)
    {
        root = null;
        template = null;

        if (string.IsNullOrWhiteSpace(directory))
        {
            return "no directory is configured";
        }

        try
        {
            var full = Path.GetFullPath(directory, contentRoot);
            if (!Directory.Exists(full))
            {
                return "the directory does not exist";
            }

            foreach (var locale in Supported)
            {
                var index = Path.Combine(full, locale, IndexFile);
                if (!File.Exists(index))
                {
                    return $"the {locale} document is missing";
                }

                _documents[locale] = File.ReadAllText(index);
            }

            var text = File.Exists(Path.Combine(full, TemplateFile))
                ? File.ReadAllText(Path.Combine(full, TemplateFile)).Trim()
                : string.Empty;
            if (!IsUsable(text))
            {
                return "the CSP template is missing or lacks the nonce or frame-ancestors directive";
            }

            root = full;
            template = text;
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "the directory could not be read";
        }
    }

    /// <summary>One line (no header splitting) that holds the nonce token and refuses framing.</summary>
    private static bool IsUsable(string template) =>
        template.Length > 0
        && !template.AsSpan().ContainsAnyInRange('\0', '\u001f')
        && template.Contains(NonceToken, StringComparison.Ordinal)
        && template.Contains(NoFramingDirective, StringComparison.Ordinal);
}
