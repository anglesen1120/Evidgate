using System.Text;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// A synthetic built console on disk: both locale folders, a hashed entry script and style, the unhashed
/// theme initializer, a font and its licence, and the CSP template the web build writes. Everything in it is
/// made up; <see cref="Canary"/> sits outside both locale folders so a traversal that succeeds is visible.
/// </summary>
internal sealed class OperatorConsoleTestDirectory : IDisposable
{
    internal const string Canary = "operator-console-canary-7f3a9c";
    internal const string HashedScript = "main-JOOPAYKZ.js";
    internal const string HashedChunk = "chunk-CXulmY_Z.js";
    internal const string HashedStyle = "styles-EL7W4UZS.css";
    internal const string HashedFont = "media/Inter-latin-variable-NRMW37G5.woff2";
    internal const string Licence = "fonts-licences/Inter-OFL.txt";
    internal const string Template =
        "default-src 'self'; script-src 'self'; style-src 'self' 'nonce-{nonce}'; img-src 'self'; "
        + "font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; "
        + "frame-ancestors 'none'";

    private OperatorConsoleTestDirectory(string root)
    {
        Root = root;
        Directory.CreateDirectory(root);
    }

    /// <summary>The directory to pass as <c>EVIDGATE:Operator:ConsoleDirectory</c>.</summary>
    internal string Root { get; }

    internal static OperatorConsoleTestDirectory Create(string? template = Template)
    {
        var directory = new OperatorConsoleTestDirectory(
            Path.Combine(Path.GetTempPath(), "evidgate-operator-console-" + Guid.CreateVersion7().ToString("N")));
        directory.WriteConsole(template);
        return directory;
    }

    internal static string IndexHtml(string locale) =>
        $"<!doctype html><html lang=\"{locale}\"><head><meta charset=\"utf-8\"><title>Evidgate operator console</title>"
        + "<base href=\"/internal/operator/console/" + locale + "/\"><script src=\"theme-init.js\"></script></head>"
        + "<body><ops-root ngCspNonce=\"__CSP_NONCE__\"></ops-root></body></html>";

    internal void WriteConsole(string? template)
    {
        foreach (var locale in new[] { "en", "vi" })
        {
            var folder = Path.Combine(Root, locale);
            Directory.CreateDirectory(Path.Combine(folder, "media"));
            Directory.CreateDirectory(Path.Combine(folder, "fonts-licences"));
            File.WriteAllText(Path.Combine(folder, "index.html"), IndexHtml(locale));
            File.WriteAllText(Path.Combine(folder, HashedScript), $"console.log('{locale} {HashedScript}');");
            File.WriteAllText(Path.Combine(folder, HashedStyle), $".{locale}{{color:#123456}}");
            File.WriteAllText(Path.Combine(folder, HashedChunk), $"console.log('{locale} {HashedChunk}');");
            File.WriteAllText(Path.Combine(folder, "theme-init.js"), "document.documentElement.dataset.theme='system';");
            File.WriteAllBytes(Path.Combine(folder, HashedFont), [0x77, 0x4f, 0x46, 0x32, 0x00, 0x01]);
            File.WriteAllText(Path.Combine(folder, Licence), "Synthetic licence text.");
        }

        File.WriteAllText(Path.Combine(Root, "canary.txt"), Canary);
        if (template is not null)
        {
            File.WriteAllText(Path.Combine(Root, "csp-template.txt"), template + "\n", Encoding.UTF8);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory is harmless; the test result is already decided.
        }
    }
}
