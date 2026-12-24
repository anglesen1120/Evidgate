using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>Payload of <c>identity.support_grant.notify</c>: the grant id and the closed event kind.</summary>
/// <param name="GrantId">The grant the event belongs to.</param>
/// <param name="Kind"><c>requested</c>, <c>approved</c> or <c>expired</c>.</param>
internal sealed record SupportGrantNotifyPayload(Guid GrantId, string? Kind)
{
    /// <summary>Keeps the grant id out of any log that formats the payload.</summary>
    public override string ToString() => nameof(SupportGrantNotifyPayload);
}

/// <summary>
/// Turns one support-grant event into one mail request per tenant administrator: request, approval and expiry.
/// It reads the grant on the database clock, so a revocation or an expiry that happened before the attempt
/// suppresses the mail, and an expiry event that runs early waits for <c>expires_at</c>.
/// </summary>
internal sealed class SupportGrantNotifyTaskHandler(
    ITenantDb db,
    IServiceScopeFactory serviceScopes) : ITaskHandler<SupportGrantNotifyPayload>
{
    /// <summary>The grant state the event reads; the clock is the database's <c>now()</c> in the same statement.</summary>
    private sealed class GrantRow
    {
        public DateTimeOffset? ApprovedAt { get; set; }

        public DateTimeOffset? RevokedAt { get; set; }

        public DateTimeOffset ExpiresAt { get; set; }

        public string Scopes { get; set; } = string.Empty;

        public DateTimeOffset Now { get; set; }
    }

    /// <inheritdoc />
    public string TaskType => SupportGrantNotifications.TaskType;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        SupportGrantNotifyPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (scope is null)
        {
            throw new InvalidOperationException("the support grant notification runs in its row's tenant scope");
        }

        if (payload.Kind is not (SupportGrantNotifications.RequestedKind
            or SupportGrantNotifications.ApprovedKind
            or SupportGrantNotifications.ExpiredKind))
        {
            return;
        }

        var grant = await db.QuerySingleOrDefaultAsync<GrantRow>(
            """
            select approved_at as ApprovedAt, revoked_at as RevokedAt, expires_at as ExpiresAt,
                   array_to_string(scopes, ',') as Scopes, now() as Now
              from public.support_grant
             where id = @grant_id
            """,
            new { grant_id = payload.GrantId },
            cancellationToken).ConfigureAwait(false);

        if (grant is null || !ShouldSend(payload.Kind, grant))
        {
            return;
        }

        await EnqueueMailAsync(payload, grant, cancellationToken).ConfigureAwait(false);
    }

    private async Task EnqueueMailAsync(
        SupportGrantNotifyPayload payload,
        GrantRow grant,
        CancellationToken cancellationToken)
    {
        // The requester and the recipient list are scoped; a task handler is a singleton.
        await using var attempt = serviceScopes.CreateAsyncScope();
        var services = attempt.ServiceProvider;
        var audience = await services.GetRequiredService<ITenantAdminMailRecipients>()
            .ListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (audience.Recipients.Count == 0)
        {
            return;
        }

        var template = payload.Kind switch
        {
            SupportGrantNotifications.RequestedKind => NotificationTemplates.SupportGrantRequested,
            SupportGrantNotifications.ApprovedKind => NotificationTemplates.SupportGrant,
            _ => NotificationTemplates.SupportGrantExpired,
        };
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [NotificationParameters.OrganizationName] = audience.OrganizationName,
            [NotificationParameters.ExpiresAt] = grant.ExpiresAt.ToString("O", CultureInfo.InvariantCulture),
        };
        if (payload.Kind == SupportGrantNotifications.RequestedKind)
        {
            parameters[NotificationParameters.Scopes] = grant.Scopes;
        }

        var usefulUntil = payload.Kind == SupportGrantNotifications.ExpiredKind
            ? (DateTimeOffset?)null
            : grant.ExpiresAt;
        var requester = services.GetRequiredService<INotificationRequester>();

        foreach (var recipient in audience.Recipients)
        {
            await requester.EnqueueAsync(
                new NotificationRequest(
                    Key: string.Create(
                        CultureInfo.InvariantCulture,
                        $"support_grant:{payload.GrantId:D}:{payload.Kind}:{recipient.MembershipId:D}"),
                    Template: template,
                    Recipient: recipient.Email,
                    Locale: recipient.Locale,
                    Parameters: parameters,
                    UsefulUntil: usefulUntil),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The closed rule for one event on the grant row: a revoked grant sends nothing, and an expiry event waits
    /// (returns by throwing) until the grant's own deadline has passed.
    /// </summary>
    private static bool ShouldSend(string kind, GrantRow grant)
    {
        if (grant.RevokedAt is not null)
        {
            return false;
        }

        return kind switch
        {
            SupportGrantNotifications.RequestedKind => grant.ExpiresAt > grant.Now,
            SupportGrantNotifications.ApprovedKind =>
                grant.ApprovedAt is not null && grant.ExpiresAt > grant.Now,
            SupportGrantNotifications.ExpiredKind => grant.ApprovedAt is not null
                && ExpiredOrDeferred(grant.ExpiresAt, grant.Now),
            _ => false,
        };
    }

    private static bool ExpiredOrDeferred(DateTimeOffset expiresAt, DateTimeOffset now)
    {
        if (expiresAt > now)
        {
            throw new TaskDeferredException(expiresAt - now);
        }

        return true;
    }
}
