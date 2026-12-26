using System.Security.Cryptography;

namespace Evidgate.BuildingBlocks.SharedKernel.Security;

/// <summary>
/// A current HMAC-SHA256 key and, during a rotation window, the previous one, each under its own version. What is
/// signed carries the version, so the verifier picks exactly one key and never tries both.
/// </summary>
public sealed class HmacKeyRing
{
    /// <summary>Shortest key this ring accepts, in bytes (256 bits of key material).</summary>
    public const int MinKeyBytes = 32;

    private readonly (int Version, byte[] Key)? _current;
    private readonly (int Version, byte[] Key)? _previous;

    /// <summary>Decodes the configured keys; an absent or unusable value leaves that slot empty.</summary>
    /// <param name="current">The current key, base64.</param>
    /// <param name="currentVersion">The version of the current key.</param>
    /// <param name="previous">The previous key, base64, or null outside a rotation.</param>
    /// <param name="previousVersion">The version of the previous key.</param>
    public HmacKeyRing(string? current, int currentVersion, string? previous, int? previousVersion)
    {
        _current = Decode(current) is { } key ? (currentVersion, key) : null;
        _previous = Decode(previous) is { } old && previousVersion is { } version ? (version, old) : null;
    }

    /// <summary>The version new signatures are made with.</summary>
    /// <exception cref="InvalidOperationException">No current key is configured.</exception>
    public int CurrentVersion => (_current ?? throw new InvalidOperationException("no key is configured")).Version;

    /// <summary>HMAC-SHA256 of <paramref name="data"/> under the key of <paramref name="version"/>.</summary>
    /// <param name="version">The key version carried by the signed value.</param>
    /// <param name="data">The signed bytes.</param>
    /// <returns>The MAC, or null when that version is not configured (retired or never issued).</returns>
    public byte[]? Sign(int version, ReadOnlySpan<byte> data)
    {
        if (_current is { } current && current.Version == version)
        {
            return HMACSHA256.HashData(current.Key, data);
        }

        return _previous is { } previous && previous.Version == version
            ? HMACSHA256.HashData(previous.Key, data)
            : null;
    }

    /// <summary>
    /// The boot rules of a key pair: a present key is base64 of at least <see cref="MinKeyBytes"/> bytes, a previous
    /// key comes with its own version and differs from the current one. Messages name keys, never values.
    /// </summary>
    /// <param name="failures">Receives one line per broken rule.</param>
    /// <param name="section">The configuration section the four settings sit in.</param>
    /// <param name="current">The current key, base64.</param>
    /// <param name="currentVersion">The version of the current key.</param>
    /// <param name="previous">The previous key, base64.</param>
    /// <param name="previousVersion">The version of the previous key.</param>
    public static void Validate(
        ICollection<string> failures,
        string section,
        string? current,
        int currentVersion,
        string? previous,
        int? previousVersion)
    {
        ArgumentNullException.ThrowIfNull(failures);

        CheckKey(failures, section, "Key", current);
        CheckKey(failures, section, "PreviousKey", previous);

        if (currentVersion < 1)
        {
            failures.Add($"{section}:KeyVersion must be at least 1");
        }

        if (string.IsNullOrWhiteSpace(previous) != previousVersion is null)
        {
            failures.Add($"{section}:PreviousKey and {section}:PreviousKeyVersion must be set together");
        }
        else if (previousVersion is { } version && (version < 1 || version == currentVersion))
        {
            failures.Add($"{section}:PreviousKeyVersion must be at least 1 and differ from {section}:KeyVersion");
        }
        else if (previousVersion is not null && SameKey(previous, current))
        {
            failures.Add($"{section}:PreviousKey must differ from {section}:Key");
        }
    }

    /// <summary>
    /// Whether two configured values are the same key. The decoded bytes are compared because base64 text can
    /// differ (whitespace) while the HMAC key does not.
    /// </summary>
    /// <param name="first">A key, base64.</param>
    /// <param name="second">Another key, base64.</param>
    /// <returns>False when either value is absent or not base64.</returns>
    public static bool SameKey(string? first, string? second) =>
        Decode(first) is { } one && Decode(second) is { } other && one.AsSpan().SequenceEqual(other);

    private static void CheckKey(ICollection<string> failures, string section, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value) && Decode(value) is not { Length: >= MinKeyBytes })
        {
            failures.Add($"{section}:{name} must be base64 of at least {MinKeyBytes} bytes");
        }
    }

    private static byte[]? Decode(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }

        var bytes = new byte[(base64.Length / 4 * 3) + 3];

        return Convert.TryFromBase64String(base64.Trim(), bytes, out var written) ? bytes[..written] : null;
    }
}
