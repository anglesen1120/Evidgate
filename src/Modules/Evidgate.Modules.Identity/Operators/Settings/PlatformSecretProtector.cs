using System.Text;
using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Microsoft.AspNetCore.DataProtection;

namespace Evidgate.Modules.Identity.Operators.Settings;

/// <summary>Seals platform secrets under the shared Data Protection key ring, one purpose chain per stored version.</summary>
internal sealed class PlatformSecretProtector(IDataProtectionProvider provider) : IPlatformSecretProtector
{
    private const string Purpose = "Evidgate.PlatformSettings.Secret.v1";

    public byte[] Protect(string group, string slot, Guid versionId, string secret) =>
        For(group, slot, versionId).Protect(Encoding.UTF8.GetBytes(secret));

    public string Unprotect(string group, string slot, Guid versionId, byte[] ciphertext) =>
        Encoding.UTF8.GetString(For(group, slot, versionId).Unprotect(ciphertext));

    private IDataProtector For(string group, string slot, Guid versionId) =>
        provider.CreateProtector(Purpose, group, slot, versionId.ToString("N"));
}
