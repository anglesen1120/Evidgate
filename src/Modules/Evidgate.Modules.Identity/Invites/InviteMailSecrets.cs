using System.Security.Cryptography;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Notifications.Contracts;
using Microsoft.AspNetCore.DataProtection;

namespace Evidgate.Modules.Identity.Invites;

/// <summary>
/// The invite token kept sealed until its mail is sent: the one place the plaintext token survives the request
/// that minted it. Rows exist only while mail is switched on, hold the token under the shared Data Protection ring,
/// and are deleted by the membership trigger when the invite changes, by the link source when the mail ends, and by
/// the retention sweep after 24 hours.
/// </summary>
/// <remarks>
/// The protector purpose names the organisation and the membership, so a ciphertext copied to another invite's
/// row does not open. Everything runs on the caller's tenant transaction; the table grants no other role access.
/// </remarks>
internal sealed class InviteMailSecrets(IDataProtectionProvider protection, ITenantDb db, INotificationDeliverySettings settings)
{
    /// <summary>The Data Protection purpose of a sealed invite token (the org and membership ids follow as sub-purposes).</summary>
    internal const string Purpose = "Evidgate.Identity.InviteMailSecret.v1";

    /// <summary>
    /// Stores the sealed <paramref name="token"/> next to the membership write that minted it, unless mail is off.
    /// Call after the membership update: the trigger of that update removes the previous mint's row first.
    /// </summary>
    /// <param name="orgId">The tenant.</param>
    /// <param name="membershipId">The membership that carries the invite.</param>
    /// <param name="inviteVersion">The membership row version after the minting write.</param>
    /// <param name="token">The plaintext token; it is returned nowhere and logged nowhere.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    public async Task SealAsync(
        Guid orgId,
        Guid membershipId,
        int inviteVersion,
        string token,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);

        if (!settings.EmailEnabled)
        {
            return;
        }

        await db.ExecuteAsync(
            """
            insert into public.invite_mail_secret (org_id, membership_id, invite_version, sealed_token)
            values (@org_id, @membership_id, @invite_version, @sealed_token)
            """,
            new
            {
                org_id = orgId,
                membership_id = membershipId,
                invite_version = inviteVersion,
                sealed_token = ProtectorFor(orgId, membershipId).Protect(token),
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The sealed row of a membership, opened; the token is null when the ring cannot open it.</summary>
    /// <param name="orgId">The tenant.</param>
    /// <param name="membershipId">The membership that carries the invite.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    /// <returns>Null when no row exists.</returns>
    public async Task<OpenedSecret?> OpenAsync(Guid orgId, Guid membershipId, CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<SealedInviteToken>(
            "select invite_version, sealed_token from public.invite_mail_secret where org_id = @org_id and membership_id = @membership_id",
            new { org_id = orgId, membership_id = membershipId },
            cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        try
        {
            return new OpenedSecret(row.InviteVersion, ProtectorFor(orgId, membershipId).Unprotect(row.SealedToken));
        }
        catch (CryptographicException)
        {
            return new OpenedSecret(row.InviteVersion, null);
        }
    }

    /// <summary>Deletes the row of exactly this mint; a newer mint's row stays.</summary>
    /// <param name="orgId">The tenant.</param>
    /// <param name="membershipId">The membership that carries the invite.</param>
    /// <param name="inviteVersion">The version the notification was requested for.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    public Task<int> DeleteAsync(Guid orgId, Guid membershipId, long inviteVersion, CancellationToken cancellationToken) =>
        db.ExecuteAsync(
            """
            delete from public.invite_mail_secret
             where org_id = @org_id and membership_id = @membership_id and invite_version = @invite_version
            """,
            new { org_id = orgId, membership_id = membershipId, invite_version = inviteVersion },
            cancellationToken);

    private IDataProtector ProtectorFor(Guid orgId, Guid membershipId) =>
        protection.CreateProtector(Purpose, orgId.ToString("D"), membershipId.ToString("D"));

    /// <summary>A sealed row opened: the mint's version and the token, or no token when the ring refused it.</summary>
    /// <param name="InviteVersion">The membership version the token was minted at.</param>
    /// <param name="Token">The plaintext token, or null.</param>
    internal sealed record OpenedSecret(long InviteVersion, string? Token)
    {
        /// <inheritdoc />
        public override string ToString() => nameof(OpenedSecret);
    }
}

/// <summary>One sealed token row as stored; never printed.</summary>
internal sealed record SealedInviteToken(long InviteVersion, string SealedToken)
{
    public override string ToString() => nameof(SealedInviteToken);
}
