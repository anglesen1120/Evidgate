using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Evidgate.Modules.Identity.Login;

/// <summary>The one-time values of an authorization-code attempt: <c>state</c>, nonce and PKCE (RFC 7636 S256).</summary>
internal static class LoginAttemptSecrets
{
    /// <summary>Entropy of each value, in bytes (32 bytes make 43 base64url characters).</summary>
    private const int SecretBytes = 32;

    internal static string New() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(SecretBytes));

    internal static string Challenge(string verifier) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    internal static bool FixedTimeEquals(string expected, string presented) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(presented));
}
