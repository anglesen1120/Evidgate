using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Identity.Invites;

/// <summary>Payload of <c>identity.invite.notify</c>: ids and the mint kind only.</summary>
/// <param name="MembershipId">The membership that carries the invite.</param>
/// <param name="OrgId">Its org (repeated in the row's tenant).</param>
/// <param name="Kind">"invite" or "resend".</param>
/// <param name="InviteVersion">The membership version the mint wrote; null in a payload enqueued before mail existed.</param>
internal sealed record InviteNotifyPayload(
    Guid MembershipId,
    Guid? OrgId,
    string? Kind,
    long? InviteVersion);

/// <summary>
/// Turns one invite mint into one mail request: reads the addressee, the org name, the invitee's language and the
/// invite expiry, and asks the Notifications channel to send the invite. It makes no network call, so it runs in the
/// consumer's tenant scope next to the request it reads.
/// </summary>
/// <remarks>
/// A revoked, accepted or lapsed invite is still requested: the send path resolves the link at send time and ends
/// the row failed with the reason instead of mailing a dead link. The request key is the mint's identity, so a
/// replayed task writes no second row.
/// </remarks>
internal sealed class InviteNotifyTaskHandler(
    ITenantDb db,
    IServiceScopeFactory serviceScopes,
    TimeProvider clock) : ITaskHandler<InviteNotifyPayload>
{
    public string TaskType => InviteNotifications.TaskType;

    public async ValueTask HandleAsync(
        InviteNotifyPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (scope is null)
        {
            throw new InvalidOperationException("the invite notification runs in its row's tenant scope");
        }

        var row = await db.QuerySingleOrDefaultAsync<InviteRecipientRow>(
            """
            select m.invited_email, m.invite_expires_at, o.name as organization_name
              from public.membership m
              join public.organization o on o.id = m.org_id
             where m.id = @membership_id
            """,
            new { membership_id = payload.MembershipId },
            cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            return;
        }

        var locale = await db.ScalarAsync<string>(
            "select evidgate.invite_recipient_locale(@membership_id)",
            new { membership_id = payload.MembershipId },
            cancellationToken).ConfigureAwait(false);

        var version = payload.InviteVersion ?? 0;
        var expiresAt = row.InviteExpiresAt ?? clock.GetUtcNow().AddHours(24);

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [NotificationParameters.OrganizationName] = row.OrganizationName,
            [NotificationParameters.MembershipId] = payload.MembershipId.ToString("D"),
            [NotificationParameters.InviteVersion] = version.ToString(CultureInfo.InvariantCulture),
            [NotificationParameters.ExpiresAt] = expiresAt.ToString("O", CultureInfo.InvariantCulture),
        };

        // The requester is scoped (it resolves the host's outbox writer), while a task handler is a singleton.
        await using var attempt = serviceScopes.CreateAsyncScope();
        var requester = attempt.ServiceProvider.GetRequiredService<INotificationRequester>();

        await requester.EnqueueAsync(
            new NotificationRequest(
                Key: string.Create(
                    CultureInfo.InvariantCulture,
                    $"invite:{payload.MembershipId:D}:{version}"),
                Template: NotificationTemplates.Invite,
                Recipient: row.InvitedEmail,
                Locale: locale,
                Parameters: parameters,
                UsefulUntil: row.InviteExpiresAt),
            cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The row the invite mail is addressed to; never printed.</summary>
internal sealed record InviteRecipientRow(string InvitedEmail, DateTimeOffset? InviteExpiresAt, string OrganizationName)
{
    public override string ToString() => nameof(InviteRecipientRow);
}
