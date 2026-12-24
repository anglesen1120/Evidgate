using System.Security.Cryptography;

namespace Evidgate.Modules.Identity.Agents;

/// <summary>A new agent key pair; the private half leaves the server in the enrolment bundle and is kept nowhere.</summary>
/// <param name="PrivateKeyPem">PKCS#8 PEM.</param>
/// <param name="PublicKey">DER SubjectPublicKeyInfo.</param>
internal sealed record AgentKeyPair(string PrivateKeyPem, byte[] PublicKey)
{
    /// <summary><c>sha256:</c> over the public key, as an operator compares it.</summary>
    public string Fingerprint => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(PublicKey));

    /// <summary>A fresh ECDSA P-256 pair.</summary>
    public static AgentKeyPair Generate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        return new AgentKeyPair(key.ExportPkcs8PrivateKeyPem(), key.ExportSubjectPublicKeyInfo());
    }

    /// <summary>The generated record form would print the private key.</summary>
    public override string ToString() => nameof(AgentKeyPair);
}
