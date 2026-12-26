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
    /// masked by the egress rules, on the whole value, before the cut.
    /// </summary>
    /// <param name="gateway">The owner of the redaction rules.</param>
    /// <param name="raw">The stored text.</param>
    /// <param name="maxChars">The most code points of the member.</param>
    internal static string? Safe(IAuthoringLlmGateway gateway, string? raw, int maxChars)
    {
        var flat = LineBreaks().Replace(UntrustedErrorText.Clean(raw), " ");
        var text = Url().Replace(flat, "[url]").Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        var redaction = gateway.Redact(text);
        return redaction.Blocked ? null : UntrustedErrorText.TruncateRunes(redaction.Text.Trim(), maxChars);
    }

    [GeneratedRegex(@"[\t\n\u2028\u2029]+", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex LineBreaks();

    // Any scheme, so a connection string goes too, and the bare www form.
    [GeneratedRegex(
        """(?:\b[a-z][a-z0-9+.-]{1,31}://|\bwww\.)[^\s"'<>]+""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMilliseconds)]
    private static partial Regex Url();
}
