using System.Text.RegularExpressions;

namespace Evidgate.Modules.Notifications;

/// <summary>
/// One place for the shapes the channel refuses: a bare address, a sender and the invite token pattern the database
/// CHECK also refuses in params. Nothing here echoes a value.
/// </summary>
internal static partial class NotificationValidation
{
    internal const int MaxParameterLength = 200;

    internal const int MaxAddressLength = 320;

    internal const int MaxSenderLength = 400;

    [GeneratedRegex(@"evgi_[0-9A-Za-z]{12}_", RegexOptions.CultureInvariant)]
    internal static partial Regex InviteTokenShape();

    /// <summary>True for C0/C1 control characters and DEL, the range the header and param checks refuse.</summary>
    internal static bool HasControlCharacter(string value)
    {
        foreach (var character in value)
        {
            if (char.IsControl(character))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Strips control characters, trims and truncates to the column's 200-character bound.</summary>
    internal static string CleanValue(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (!char.IsControl(character))
            {
                builder.Append(character);
            }
        }

        var cleaned = builder.ToString().Trim();
        return cleaned.Length > MaxParameterLength
            ? cleaned[..MaxParameterLength]
            : cleaned;
    }

    /// <summary>One bare address: no control character, whitespace, angle bracket or list separator.</summary>
    internal static bool IsValidBareAddress(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length < 3 || value.Length > MaxAddressLength)
        {
            return false;
        }

        if (HasControlCharacter(value) || value.IndexOfAny([' ', '<', '>', ',', ';', '"', '(', ')', '[', ']', '\\']) >= 0)
        {
            return false;
        }

        var at = value.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at != value.LastIndexOf('@') || at == value.Length - 1)
        {
            return false;
        }

        // No length limit per part: an address the invite route accepted must not be refused here, and the
        // provider answers for one it cannot deliver to.
        var local = value[..at];
        var domain = value[(at + 1)..];
        if (!domain.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var character in local)
        {
            if (!IsAtomCharacter(character) && character != '.')
            {
                return false;
            }
        }

        var labels = domain.Split('.');
        foreach (var label in labels)
        {
            if (label.Length == 0 || label[0] == '-' || label[^1] == '-')
            {
                return false;
            }

            foreach (var character in label)
            {
                if (!char.IsLetterOrDigit(character) && character != '-')
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>The sender: a bare address, or <c>Name &lt;address&gt;</c> with a control-free display name.</summary>
    internal static bool IsValidSender(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxSenderLength
            || Email.ResendEmailSender.ContainsControlOrSeparator(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        var open = trimmed.IndexOf('<', StringComparison.Ordinal);
        if (open < 0)
        {
            return trimmed.IndexOf('>', StringComparison.Ordinal) < 0 && IsValidBareAddress(trimmed);
        }

        if (trimmed.IndexOf('<', open + 1) >= 0 || !trimmed.EndsWith('>'))
        {
            return false;
        }

        var name = trimmed[..open].Trim();
        if (name.Length is 0 or > 200 || name.IndexOfAny(['<', '>', ',', ';']) >= 0)
        {
            return false;
        }

        return IsValidBareAddress(trimmed[(open + 1)..^1]);
    }

    /// <summary>The domain of a valid sender, lower-cased, or null when the sender has none.</summary>
    internal static string? SenderDomain(string? sender)
    {
        if (!IsValidSender(sender))
        {
            return null;
        }

        var trimmed = sender!.Trim();
        var close = trimmed.EndsWith('>') ? trimmed.Length - 1 : trimmed.Length;
        var open = trimmed.IndexOf('<', StringComparison.Ordinal);
        var address = trimmed[(open + 1)..close];
        return address[(address.IndexOf('@', StringComparison.Ordinal) + 1)..].ToLowerInvariant();
    }

    /// <summary>An absolute http(s) base URL without user information.</summary>
    internal static bool IsValidBaseUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2048 || HasControlCharacter(value))
        {
            return false;
        }

        return Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && string.IsNullOrEmpty(uri.UserInfo);
    }

    /// <summary>The provider's id or error code as the column allows: a bounded token, or null.</summary>
    internal static string? NormalizeCode(string? value, string fallback)
    {
        if (string.IsNullOrEmpty(value))
        {
            return fallback;
        }

        foreach (var character in value)
        {
            if (!(character is >= 'a' and <= 'z' or >= '0' and <= '9' or '_'))
            {
                return fallback;
            }
        }

        return value.Length is >= 1 and <= 64 ? value : fallback;
    }

    internal static string? NormalizeProviderMessageId(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 200 || HasControlCharacter(value))
        {
            return null;
        }

        return value;
    }

    /// <summary>The domain half of an address for logs, never the whole address.</summary>
    internal static string RecipientDomain(string? address)
    {
        if (string.IsNullOrEmpty(address))
        {
            return "unknown";
        }

        var at = address.LastIndexOf('@');
        return at < 0 || at == address.Length - 1 ? "unknown" : address[(at + 1)..];
    }

    private static bool IsAtomCharacter(char character) =>
        char.IsLetterOrDigit(character) || character is '.' or '_' or '-' or '+' or '%' or '!' or '#' or '$' or '\''
            or '&' or '*' or '/' or '=' or '?' or '^' or '`' or '{' or '|' or '}' or '~';
}
