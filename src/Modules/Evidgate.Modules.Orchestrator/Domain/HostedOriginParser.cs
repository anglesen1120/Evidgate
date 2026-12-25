using System.Globalization;
using System.Net;
using Evidgate.BuildingBlocks.SharedKernel.Security;

namespace Evidgate.Modules.Orchestrator.Domain;

/// <summary>
/// Reads the origin a project declares for the hosted runner. The text is parsed by hand, never by <see cref="Uri"/>
/// (whose canonicalization accepts short and hex address forms, user information and a stray path); an international
/// name is mapped to ASCII first and then every host rule runs on that ASCII result, so a full-width digit or an
/// ideographic dot cannot carry an address or <c>localhost</c> past a rule. The host is never resolved.
/// </summary>
internal static class HostedOriginParser
{
    private const int MaxHostLength = 253;
    private const int MaxLabelLength = 63;
    private const int MaxPortDigits = 5;
    private const string Scheme = "https://";

    /// <summary>The origin, or null with the reason code that names the first rule it broke.</summary>
    /// <param name="text">The caller's text, for example <c>https://staging.example.com:8443</c>.</param>
    /// <param name="reason">The refusal reason when the result is null; empty otherwise.</param>
    internal static HostedOrigin? Parse(string? text, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrEmpty(text))
        {
            reason = "empty";
            return null;
        }

        if (!UnicodeCleanliness.IsClean(text) || text.Any(c => char.IsWhiteSpace(c) || c is '\\' or '%'))
        {
            reason = "invalid_character";
            return null;
        }

        if (!text.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            reason = "scheme_not_https";
            return null;
        }

        var authority = text[Scheme.Length..];
        if (authority.AsSpan().IndexOfAny('/', '?', '#') is var cut and >= 0)
        {
            reason = authority[cut] switch { '/' => "path", '?' => "query", _ => "fragment" };
            return null;
        }

        return ParseAuthority(authority, out reason);
    }

    private static HostedOrigin? ParseAuthority(string authority, out string reason)
    {
        reason = string.Empty;
        if (authority.Contains('@', StringComparison.Ordinal))
        {
            reason = "user_info";
            return null;
        }

        if (authority.Contains('*', StringComparison.Ordinal))
        {
            reason = "wildcard";
            return null;
        }

        // A bracket, or a second colon, can only be an IPv6 literal.
        var colons = authority.Count(c => c == ':');
        if (authority.StartsWith('[') || colons > 1)
        {
            reason = "address_literal";
            return null;
        }

        var host = authority;
        var port = HostedOrigin.DefaultPort;
        if (colons == 1)
        {
            var colon = authority.IndexOf(':', StringComparison.Ordinal);
            host = authority[..colon];
            if (!TryReadPort(authority[(colon + 1)..], out port, out reason))
            {
                return null;
            }
        }

        var ascii = ToAsciiHost(host, out reason);

        return ascii is not null && CheckHost(ascii, out reason) ? new HostedOrigin(ascii, port) : null;
    }

    private static bool TryReadPort(string text, out int port, out string reason)
    {
        port = 0;
        reason = string.Empty;
        if (text.Length == 0)
        {
            reason = "port_empty";
            return false;
        }

        // ASCII digits only: int.Parse would also take a sign, and full-width digits are not a port.
        if (text.Length > MaxPortDigits || !text.All(char.IsAsciiDigit)
            || (port = int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture)) is < 1 or > 65535)
        {
            reason = "port_invalid";
            return false;
        }

        return true;
    }

    /// <summary>The lower-case ASCII form of <paramref name="host"/>, or null with the reason it has none.</summary>
    private static string? ToAsciiHost(string host, out string reason)
    {
        reason = string.Empty;
        if (host.Length == 0)
        {
            reason = "empty_host";
            return null;
        }

        var mapper = new IdnMapping { AllowUnassigned = false, UseStd3AsciiRules = true };
        try
        {
            if (host.Any(c => !char.IsAscii(c)))
            {
                host = mapper.GetAscii(host);
            }
            else if (host.Contains("xn--", StringComparison.OrdinalIgnoreCase))
            {
                // A punycode label that does not decode names no host.
                _ = mapper.GetUnicode(host);
            }
        }
        catch (ArgumentException)
        {
            reason = "host_invalid";
            return null;
        }

        return host.ToLowerInvariant();
    }

    /// <summary>Every host rule, applied to the ASCII form.</summary>
    private static bool CheckHost(string host, out string reason)
    {
        reason = string.Empty;
        if (host.Contains('*', StringComparison.Ordinal))
        {
            reason = "wildcard";
        }
        else if (host.EndsWith('.'))
        {
            reason = "trailing_dot";
        }
        else if (host.Length > MaxHostLength)
        {
            reason = "host_too_long";
        }
        else if (!LabelsAreWellFormed(host.Split('.'), out reason))
        {
            // The reason is set by the label check.
        }
        else if (IsAddressLiteral(host))
        {
            reason = "address_literal";
        }
        else if (PublicNetworkAddress.IsBlockedName(host))
        {
            reason = "blocked_name";
        }

        return reason.Length == 0;
    }

    private static bool LabelsAreWellFormed(string[] labels, out string reason)
    {
        reason = string.Empty;
        foreach (var label in labels)
        {
            if (label.Length is 0 or > MaxLabelLength)
            {
                reason = "label_length";
                return false;
            }

            if (label[0] == '-' || label[^1] == '-' || !label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                reason = "label_shape";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// An address in any notation: dotted decimal, one integer, hex (<c>0x7f.1</c>), octal and short forms like
    /// <c>127.1</c> are all labels that parse as a number, while no public host name has only numeric labels.
    /// </summary>
    private static bool IsAddressLiteral(string host)
    {
        if (IPAddress.TryParse(host, out _))
        {
            return true;
        }

        var labels = host.Split('.');
        return labels.Length > 0 && labels.All(IsNumericLabel);
    }

    private static bool IsNumericLabel(string label)
    {
        if (label.Length == 0)
        {
            return false;
        }

        if (label.StartsWith("0x", StringComparison.Ordinal))
        {
            return label.Length == 2 || label.AsSpan(2).IndexOfAnyExcept(HexDigits) < 0;
        }

        return label.All(char.IsAsciiDigit);
    }

    private static readonly System.Buffers.SearchValues<char> HexDigits =
        System.Buffers.SearchValues.Create("0123456789abcdef");
}
