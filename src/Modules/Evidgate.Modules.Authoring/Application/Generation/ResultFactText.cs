using System.Text.RegularExpressions;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Ingestion.Contracts;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>Customer text as it may stand in a fact record: one line, without URLs, masked and cut.</summary>
internal static partial class ResultFactText
{
    private const int RegexTimeoutMilliseconds = 1000;

    /// <summary>
    /// The text the model is given, or null when redaction cannot mask it safely. A record is written one member per
    /// line, so line breaks are flattened: no value can pose as another member. E-mail addresses and secrets are
    /// masked by the egress rules, on the whole value, before the cut and before URLs go: a URL glued to the label
    /// of a secret must not take the label away from the rule that needs it.
    /// </summary>
    /// <param name="gateway">The owner of the redaction rules.</param>
    /// <param name="raw">The stored text.</param>
    /// <param name="maxChars">The most code points of the member.</param>
    internal static string? Safe(IAuthoringLlmGateway gateway, string? raw, int maxChars)
    {
        // Every line ending becomes one the cleaner keeps: a stripped carriage return would glue two lines together.
        var flat = LineBreaks().Replace(UntrustedErrorText.Clean(raw?.ReplaceLineEndings("\n")), " ").Trim();
        if (flat.Length == 0)
        {
            return string.Empty;
        }

        var redaction = gateway.Redact(flat);
        return redaction.Blocked
            ? null
            : UntrustedErrorText.TruncateRunes(Url().Replace(redaction.Text, "[url]").Trim(), maxChars);
    }

    /// <summary>True when the text holds what <see cref="Safe"/> would have replaced as a URL.</summary>
    /// <param name="text">The text.</param>
    internal static bool HasUrl(string text) => Url().IsMatch(text);

    [GeneratedRegex(@"[\t\n]+", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex LineBreaks();

    // Any scheme, so a connection string goes too, with plain or JSON-escaped slashes (up to two encodings); the
    // protocol-relative form only with both slashes escaped alike and before a dotted host, so a locator such as
    // //button or a printed pattern such as /\/a.b/ stays; and the bare www form. An apostrophe belongs to the URL
    // only when more of it follows, so a quoted URL keeps its closing quote.
    [GeneratedRegex(
        """(?:\b[a-z][a-z0-9+.-]{1,31}:(?:\\{0,3}/){2}|(?<![a-z0-9:/\\])(?<e>\\{0,3})/\k<e>/(?=[a-z0-9-]+\.[a-z0-9-])|\bwww\.)(?:[^\s"'<>]|'(?=[^\s"'<>),;]))+""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMilliseconds)]
    private static partial Regex Url();
}
