using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Usage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Usage.Application.Quota;

/// <summary>
/// Turns one quota warning into one mail request per tenant administrator. It makes no network call, so it runs
/// in the row's own tenant scope and the requests commit with the task's outcome.
/// </summary>
/// <remarks>
/// A project counter and the organization counter each warn, and many batches race for the transition, so the
/// task is not the unit of mail: the request key names the metric, the month and the administrator, and a second
/// task for the same triple writes nothing. A warning that is not for the database's current month is a backlog
/// drained late and is dropped, because a month-old "you are at 80%" would mislead. Whether the organization
/// wants the mail is the send path's decision (the <c>quota_warning</c> preference), not repeated here.
/// </remarks>
internal sealed class QuotaWarningNotifyHandler(IServiceScopeFactory serviceScopes) : ITaskHandler<QuotaWarningPayload>
{
    public string TaskType => QuotaWarningTask.TaskType;

    public async ValueTask HandleAsync(
        QuotaWarningPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (scope is null)
        {
            throw new InvalidOperationException("the quota warning notification runs in its row's tenant scope");
        }

        // The requester, the recipients and the counter store are scoped; a task handler is a singleton.
        await using var attempt = serviceScopes.CreateAsyncScope();
        var services = attempt.ServiceProvider;

        var clock = await services.GetRequiredService<QuotaCounterStore>()
            .CurrentPeriodClockAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!string.Equals(clock.Period, payload.Period, StringComparison.Ordinal))
        {
            return;
        }

        var audience = await services.GetRequiredService<ITenantAdminMailRecipients>()
            .ListAsync(cancellationToken)
            .ConfigureAwait(false);

        var requester = services.GetRequiredService<INotificationRequester>();
        var percent = UsedPercent(payload.Used, payload.QuotaLimit);

        foreach (var recipient in audience.Recipients)
        {
            await requester.EnqueueAsync(
                new NotificationRequest(
                    Key: string.Create(
                        CultureInfo.InvariantCulture,
                        $"quota_warning:{payload.Metric}:{payload.Period}:{recipient.MembershipId:D}"),
                    Template: NotificationTemplates.QuotaWarning,
                    Recipient: recipient.Email,
                    Locale: recipient.Locale,
                    Parameters: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [NotificationParameters.OrganizationName] = audience.OrganizationName,
                        [NotificationParameters.Metric] = payload.Metric,
                        [NotificationParameters.UsedPercent] = percent,
                        [NotificationParameters.Period] = payload.Period,
                    }),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The whole percent of <paramref name="limit"/> that <paramref name="used"/> holds, rounded down so a mail never
    /// says 100 before the limit is reached; 100 for a limit that is not positive, where every unit is over it.
    /// </summary>
    /// <param name="used">The usage at the crossing.</param>
    /// <param name="limit">The effective limit the gate stamped into the task.</param>
    internal static string UsedPercent(decimal used, decimal limit) =>
        limit <= 0
            ? "100"
            : decimal.Floor(used * 100m / limit).ToString("0", CultureInfo.InvariantCulture);
}
