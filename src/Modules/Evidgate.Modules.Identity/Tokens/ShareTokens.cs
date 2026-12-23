using System.Security.Cryptography;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Identity.Ci;

namespace Evidgate.Modules.Identity.Tokens;

/// <summary>
/// Report share tokens over the shared credential pepper ring (<see cref="CiSecrets"/>): the same HMAC-SHA256 key
/// material and rotation as API and ingest tokens, with a purpose label in front of the secret so a share hash can
/// never equal another token type's hash of the same secret.
/// </summary>
internal sealed class ShareTokens(CiSecrets secrets) : IShareTokens
{
    /// <summary>The domain-separation label prepended to every HMAC input of this token type.</summary>
    internal const string PurposeLabel = "evidgate.share-token.v1:";

    private static readonly byte[] Purpose = CiSecrets.Bytes(PurposeLabel);

    /// <inheritdoc />
    public bool CanIssue => secrets.CanHash;

    /// <inheritdoc />
    public IssuedShareToken Issue()
    {
        var generated = ShareTokenFormat.Generate();
        var (version, hash) = secrets.HashCurrent(Input(generated.Secret));

        return new IssuedShareToken(generated.Prefix, generated.Full, version, hash);
    }

    /// <inheritdoc />
    public bool TryParse(string? token, out string prefix, out string secret) =>
        ShareTokenFormat.TryParse(token, out prefix, out secret);

    /// <inheritdoc />
    public bool Matches(int pepperVersion, string secret, ReadOnlySpan<byte> storedHash)
    {
        ArgumentNullException.ThrowIfNull(secret);

        var expected = secrets.HashWithVersion(pepperVersion, Input(secret));

        return expected is not null && CryptographicOperations.FixedTimeEquals(expected, storedHash);
    }

    // Purpose label || UTF-8 secret, so the HMAC input differs from the bare secret another token type hashes.
    private static byte[] Input(string secret)
    {
        var secretBytes = CiSecrets.Bytes(secret);
        var input = new byte[Purpose.Length + secretBytes.Length];
        Purpose.CopyTo(input, 0);
        secretBytes.CopyTo(input, Purpose.Length);

        return input;
    }
}
