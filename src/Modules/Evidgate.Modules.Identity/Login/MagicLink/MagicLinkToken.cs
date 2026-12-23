using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Evidgate.Modules.Identity.Login.MagicLink;

/// <summary>
/// The one-time link token: 32 random bytes as base64url (43 characters, no padding). It travels in the URL
/// fragment of the link, reaches the database only as its HMAC, and never appears in a log, metric or audit row.
/// </summary>
internal static class MagicLinkToken
{
    /// <summary>Token length in characters (base64url of 32 bytes without padding).</summary>
    internal const int Length = 43;

    private static readonly Regex Shape = new("^[A-Za-z0-9_-]{43}$", RegexOptions.Compiled);

    /// <summary>Whether <paramref name="token"/> has the shape and length a link token always has.</summary>
    /// <param name="token">The presented token, or null.</param>
    public static bool IsWellFormed(string? token) => token is { Length: Length } && Shape.IsMatch(token);

    /// <summary>A fresh random token, base64url without padding.</summary>
    public static string Create() => RandomSecret();

    /// <summary>A fresh random browser secret, base64url without padding (256 bits).</summary>
    public static string RandomSecret() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
