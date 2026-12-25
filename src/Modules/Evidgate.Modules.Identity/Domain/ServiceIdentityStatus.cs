namespace Evidgate.Modules.Identity.Domain;

/// <summary>
/// The derived status of a service identity; revocation wins over rotation, rotation over expiry, as each is the
/// deliberate act. Authentication uses the key's effective end instead, so a rotated key lasts until its overlap ends.
/// </summary>
internal static class ServiceIdentityStatus
{
    internal const string Active = "active";

    internal const string Rotated = "rotated";

    internal const string Expired = "expired";

    internal const string Revoked = "revoked";

    internal static string At(DateTimeOffset? revokedAt, Guid? rotatedToId, DateTimeOffset expiresAt, DateTimeOffset now) =>
        revokedAt is not null ? Revoked
        : rotatedToId is not null ? Rotated
        : expiresAt <= now ? Expired
        : Active;

    /// <summary>The effective end of the key: a rotated identity stops at its overlap end, else at its own expiry.</summary>
    internal static DateTimeOffset KeyEndsAt(DateTimeOffset? rotationEndsAt, DateTimeOffset expiresAt) =>
        rotationEndsAt ?? expiresAt;

    /// <summary>What authentication reads: revoked, expired (its key ending included) or active.</summary>
    internal static string AuthState(
        DateTimeOffset? revokedAt,
        DateTimeOffset? rotationEndsAt,
        DateTimeOffset expiresAt,
        DateTimeOffset now) =>
        revokedAt is not null ? Revoked
        : KeyEndsAt(rotationEndsAt, expiresAt) <= now ? Expired
        : Active;
}
