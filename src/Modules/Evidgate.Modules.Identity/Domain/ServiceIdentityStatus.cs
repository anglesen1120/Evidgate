namespace Evidgate.Modules.Identity.Domain;

/// <summary>The derived status of a service identity; revocation wins over expiry, as it is the deliberate act.</summary>
internal static class ServiceIdentityStatus
{
    internal const string Active = "active";

    internal const string Expired = "expired";

    internal const string Revoked = "revoked";

    internal static string At(DateTimeOffset? revokedAt, DateTimeOffset expiresAt, DateTimeOffset now) =>
        revokedAt is not null ? Revoked
        : expiresAt <= now ? Expired
        : Active;
}
