using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Evidgate.Modules.Notifications.Endpoints;

/// <summary>
/// Verifies a Svix-signed webhook, the scheme Resend uses: HMAC-SHA256 over <c>{id}.{timestamp}.{raw body}</c>
/// with the decoded signing secret, sent as a space-separated list of <c>v1,{base64}</c> entries.
/// Sources (not yet proven against a live account): resend.com/docs/webhooks/verify-webhooks-requests and
/// docs.svix.com/receiving/verifying-payloads/how-manual.
/// </summary>
internal static class SvixSignature
{
    internal const int MaxIdLength = 200;
    internal const int MaxSignatureHeaderLength = 2048;

    private const int MaxTimestampLength = 12;
    private const int MaxSignatureEntries = 16;
    private const int DigestBytes = 32;
    private const string VersionPrefix = "v1,";

    /// <summary>Either side of the clock the timestamp may sit.</summary>
    internal static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    /// <summary>
    /// One answer for every way to fail, so a caller cannot tell a bad signature from a stale timestamp. Any
    /// matching <c>v1</c> entry passes, which is how Svix rotates a secret.
    /// </summary>
    internal static bool IsValid(
        byte[] key,
        string? id,
        string? timestamp,
        string? signatures,
        ReadOnlySpan<byte> body,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength
            || string.IsNullOrEmpty(timestamp) || timestamp.Length > MaxTimestampLength
            || string.IsNullOrEmpty(signatures) || signatures.Length > MaxSignatureHeaderLength
            || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || Math.Abs(now.ToUnixTimeSeconds() - seconds) > Tolerance.TotalSeconds)
        {
            return false;
        }

        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        hmac.AppendData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{id}.{timestamp}.")));
        hmac.AppendData(body);
        Span<byte> expected = stackalloc byte[DigestBytes];
        hmac.GetHashAndReset(expected);

        return AnyEntryMatches(signatures, expected);
    }

    private static bool AnyEntryMatches(string signatures, ReadOnlySpan<byte> expected)
    {
        Span<byte> candidate = stackalloc byte[DigestBytes + 3];
        var matched = false;
        var seen = 0;

        // Every entry up to the cap is compared, so the time taken does not say which one matched.
        foreach (var range in signatures.AsSpan().Split(' '))
        {
            var entry = signatures.AsSpan(range);
            if (entry.IsEmpty)
            {
                continue;
            }

            if (++seen > MaxSignatureEntries)
            {
                break;
            }

            if (entry.StartsWith(VersionPrefix, StringComparison.Ordinal)
                && Convert.TryFromBase64Chars(entry[VersionPrefix.Length..], candidate, out var written)
                && written == DigestBytes
                && CryptographicOperations.FixedTimeEquals(candidate[..DigestBytes], expected))
            {
                matched = true;
            }
        }

        return matched;
    }
}
