namespace Evidgate.BuildingBlocks.Persistence.PlatformSettings;

/// <summary>
/// Seals a secret for storage under the deployment's shared key ring, bound to its group, slot and version so a
/// ciphertext moved to another row does not open. Implemented by the module that owns the key ring.
/// </summary>
public interface IPlatformSecretProtector
{
    /// <summary>The ciphertext to store.</summary>
    byte[] Protect(string group, string slot, Guid versionId, string secret);

    /// <summary>The secret; throws <see cref="System.Security.Cryptography.CryptographicException"/> when it does not open.</summary>
    string Unprotect(string group, string slot, Guid versionId, byte[] ciphertext);
}
