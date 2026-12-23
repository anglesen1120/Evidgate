using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Notifications.Contracts;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Invites;

/// <summary>
/// Renders the invite link at send time from the sealed token the mint left, so the token never enters a
/// notification row. It also says why there is no link when the invite stopped working (revoked, used, lapsed or
/// replaced by a resend), which ends the mail failed with that reason instead of sending a dead link.
/// </summary>
/// <remarks>
/// Both calls run in the send path's tenant transaction. The link is built only from the configured
/// <see cref="LoginOptions.PublicBaseUrl"/> origin; the token is the only variable part and it is escaped.
/// </remarks>
internal sealed class InviteLinkSource(
    ITenantDb db,
    InviteMailSecrets secrets,
    IOptions<LoginOptions> login,
    TimeProvider clock) : INotificationLinkSource
{
    public string Template => NotificationTemplates.Invite;

    public async Task<NotificationLink> ResolveAsync(
        Guid orgId,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        if (!TryRead(parameters, out var membershipId, out var inviteVersion))
        {
            return NotificationLink.Unavailable("secret_unavailable");
        }

        var membership = await db.QuerySingleOrDefaultAsync<InviteMembershipState>(
            "select status, invite_expires_at from public.membership where org_id = @org_id and id = @membership_id",
            new { org_id = orgId, membership_id = membershipId },
            cancellationToken).ConfigureAwait(false);

        if (membership is null)
        {
            return NotificationLink.Unavailable("secret_unavailable");
        }

        if (string.Equals(membership.Status, MembershipStatus.Revoked, StringComparison.Ordinal)
            || string.Equals(membership.Status, MembershipStatus.Removed, StringComparison.Ordinal))
        {
            return NotificationLink.Unavailable("invite_revoked");
        }

        if (string.Equals(membership.Status, MembershipStatus.Active, StringComparison.Ordinal))
        {
            return NotificationLink.Unavailable("invite_used");
        }

        if (string.Equals(membership.Status, MembershipStatus.Expired, StringComparison.Ordinal)
            || (membership.InviteExpiresAt is { } expiresAt && expiresAt <= clock.GetUtcNow()))
        {
            return NotificationLink.Unavailable("invite_expired");
        }

        // Only a newer mint supersedes: the row version also moves when a pending invitee's role changes.
        var opened = await secrets.OpenAsync(orgId, membershipId, cancellationToken).ConfigureAwait(false);

        if (opened is null)
        {
            return NotificationLink.Unavailable("secret_unavailable");
        }

        if (opened.InviteVersion > inviteVersion)
        {
            return NotificationLink.Unavailable("invite_superseded");
        }

        if (opened.InviteVersion < inviteVersion || string.IsNullOrEmpty(opened.Token))
        {
            return NotificationLink.Unavailable("secret_unavailable");
        }

        if (Origin() is not { } origin)
        {
            return NotificationLink.Unavailable("public_base_url_unset");
        }

        return NotificationLink.Ready(new Uri(origin + "/invite#invite_token=" + Uri.EscapeDataString(opened.Token)));
    }

    public async Task ReleaseAsync(
        Guid orgId,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        if (!TryRead(parameters, out var membershipId, out var inviteVersion))
        {
            return;
        }

        await secrets.DeleteAsync(orgId, membershipId, inviteVersion, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The configured public base URL's origin, or null when it is absent or not an absolute https URL.</summary>
    private string? Origin()
    {
        var configured = login.Value.PublicBaseUrl;

        if (string.IsNullOrWhiteSpace(configured)
            || !Uri.TryCreate(configured, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrEmpty(uri.Host))
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Authority);
    }

    private static bool TryRead(
        IReadOnlyDictionary<string, string> parameters,
        out Guid membershipId,
        out long inviteVersion)
    {
        membershipId = Guid.Empty;
        inviteVersion = 0;

        return parameters.TryGetValue(NotificationParameters.MembershipId, out var rawMembership)
            && Guid.TryParse(rawMembership, out membershipId)
            && parameters.TryGetValue(NotificationParameters.InviteVersion, out var rawVersion)
            && long.TryParse(rawVersion, NumberStyles.Integer, CultureInfo.InvariantCulture, out inviteVersion)
            && inviteVersion >= 0;
    }
}

/// <summary>The membership facts the link's availability depends on; never printed.</summary>
internal sealed record InviteMembershipState(string Status, DateTimeOffset? InviteExpiresAt)
{
    public override string ToString() => nameof(InviteMembershipState);
}
