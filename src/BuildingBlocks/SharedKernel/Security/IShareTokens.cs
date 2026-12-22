namespace Evidgate.BuildingBlocks.SharedKernel.Security;

/// <summary>
/// The port a report share link is minted, parsed and verified through. The implementation owns the token text,
/// the random material and the HMAC purpose label; callers only see the prefix (the public lookup key), the one-time
/// token text and the stored hash.
/// </summary>
public interface IShareTokens
{
    /// <summary>Whether key material is configured, i.e. a link can be issued and an existing one verified.</summary>
    bool CanIssue { get; }

    /// <summary>Mints a fresh share token and the hash to store beside its public prefix.</summary>
    IssuedShareToken Issue();

    /// <summary>Splits a presented token into its public prefix and secret half; false when it is not shaped like one.</summary>
    /// <param name="token">The presented string.</param>
    /// <param name="prefix">The public prefix on success, empty otherwise.</param>
    /// <param name="secret">The secret half on success, empty otherwise.</param>
    bool TryParse(string? token, out string prefix, out string secret);

    /// <summary>
    /// Fixed-time check that <paramref name="secret"/> hashes under <paramref name="pepperVersion"/> to
    /// <paramref name="storedHash"/>; false when that pepper version is no longer configured.
    /// </summary>
    /// <param name="pepperVersion">The stored pepper version of the row.</param>
    /// <param name="secret">The presented secret half.</param>
    /// <param name="storedHash">The stored HMAC.</param>
    bool Matches(int pepperVersion, string secret, ReadOnlySpan<byte> storedHash);
}

/// <summary>
/// A freshly issued share token. <see cref="ToString"/> never prints the token text, so a stray log or exception
/// message cannot carry the credential.
/// </summary>
public sealed class IssuedShareToken
{
    /// <summary>Creates an issued token from its parts.</summary>
    /// <param name="prefix">The public lookup prefix.</param>
    /// <param name="token">The full token text, shown to the author once.</param>
    /// <param name="pepperVersion">The pepper version the hash was computed under.</param>
    /// <param name="hash">The HMAC-SHA256 of the secret half.</param>
    public IssuedShareToken(string prefix, string token, int pepperVersion, byte[] hash)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        ArgumentException.ThrowIfNullOrEmpty(token);
        ArgumentNullException.ThrowIfNull(hash);

        Prefix = prefix;
        Token = token;
        PepperVersion = pepperVersion;
        Hash = hash;
    }

    /// <summary>The public lookup prefix.</summary>
    public string Prefix { get; }

    /// <summary>The full token text, shown once at issue and never stored.</summary>
    public string Token { get; }

    /// <summary>The pepper version the hash was computed under.</summary>
    public int PepperVersion { get; }

    /// <summary>The HMAC-SHA256 of the secret half.</summary>
    public byte[] Hash { get; }

    /// <inheritdoc />
    public override string ToString() => "IssuedShareToken(token redacted)";
}
