using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Notifications.Application;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Templates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Notifications.Delivery;

/// <summary>Payload of one <c>notification.send</c> task: the notification row it drives.</summary>
internal sealed record NotificationSendPayload(Guid NotificationId);

/// <summary>
/// Sends one mail in two short tenant transactions around the provider call: the first claims the row and resolves
/// its link, the provider runs with no scope open, and the second records the outcome. A crash between the call and
/// the record leaves the row <c>sending</c>, and the next attempt re-sends the same idempotency key.
/// </summary>
internal sealed partial class NotificationSendHandler(
    ITenantScopeFactory scopes,
    NotificationStore store,
    EmailSuppressions suppressions,
    IServiceScopeFactory serviceScopes,
    TimeProvider clock,
    ILogger<NotificationSendHandler> logger) : ITransactionlessTaskHandler<NotificationSendPayload>
{
    internal const string TaskTypeName = "notification.send";

    internal const string AddressSuppressedCode = "address_suppressed";

    internal const string CategoryOptedOutCode = "category_opted_out";

    internal static readonly TimeSpan DeferWhileUseful = TimeSpan.FromMinutes(5);

    internal static readonly TimeSpan DeferWhenStale = TimeSpan.FromHours(1);

    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);

    /// <inheritdoc />
    public string TaskType => TaskTypeName;

    /// <inheritdoc />
    public async ValueTask HandleAsync(NotificationSendPayload payload, Guid orgId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        await using var attempt = serviceScopes.CreateAsyncScope();
        var services = attempt.ServiceProvider;
        var settings = services.GetRequiredService<INotificationDeliverySettings>();
        var sender = services.GetRequiredService<IEmailSender>();
        var sources = services.GetServices<INotificationLinkSource>().ToList();

        var claim = await ClaimAsync(payload.NotificationId, orgId, settings, sources, cancellationToken)
            .ConfigureAwait(false);
        if (claim is not { } claimed)
        {
            return;
        }

        var (row, message) = claimed;
        EmailSendResult result;
        try
        {
            result = await sender.SendAsync(message, row.Id.ToString("D"), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (row.Attempts >= TaskQueueWriter.DefaultMaxAttempts
            && !cancellationToken.IsCancellationRequested)
        {
            // No further run exists, so an unclassified failure on the last one ends the row instead of leaving it sending.
            result = new EmailSendResult(EmailSendOutcome.Retryable, ErrorCode: "send_error");
        }

        await RecordAsync(row, result, orgId, sources, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(NotificationRow Row, EmailMessage Message)?> ClaimAsync(
        Guid notificationId,
        Guid orgId,
        INotificationDeliverySettings settings,
        IReadOnlyList<INotificationLinkSource> sources,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var scope = await scopes.BeginAsync(orgId, null, false, cancellationToken).ConfigureAwait(false);
        var row = await store.LockAsync(notificationId, cancellationToken).ConfigureAwait(false);
        if (row is null || NotificationStates.IsTerminal(row.State))
        {
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            NotificationLog.Skipped(logger, notificationId, orgId, row?.State ?? "missing");
            return null;
        }

        // Without a pepper no address can be checked, so nothing may leave: the row waits like it does while mail is off.
        if (!settings.EmailEnabled || !suppressions.CanHash)
        {
            NotificationLog.Deferred(logger, row.Id, row.Template, orgId);
            throw new TaskDeferredException(now < row.ExpiresAt ? DeferWhileUseful : DeferWhenStale);
        }

        if (row.ExpiresAt <= now)
        {
            await FinishFailedAsync(row, "expired_before_send", orgId, scope, sources, "expired", "expired_before_send", cancellationToken)
                .ConfigureAwait(false);
            return null;
        }

        if (row.Attempts >= TaskQueueWriter.DefaultMaxAttempts)
        {
            await FinishDeadLetterAsync(row, "attempts_exhausted", orgId, scope, sources, cancellationToken)
                .ConfigureAwait(false);
            return null;
        }

        if (await SuppressionCodeAsync(row, orgId, cancellationToken).ConfigureAwait(false) is { } suppressedCode)
        {
            await FinishSuppressedAsync(row, suppressedCode, orgId, scope, sources, cancellationToken)
                .ConfigureAwait(false);
            return null;
        }

        // Rendered before the claim: a row that cannot be turned into a mail ends here instead of staying claimed.
        var (message, failure) = await ComposeAsync(row, orgId, sources, cancellationToken).ConfigureAwait(false);
        if (message is null)
        {
            await FinishFailedAsync(row, failure!, orgId, scope, sources, "failed", failure!, cancellationToken)
                .ConfigureAwait(false);
            return null;
        }

        var affected = await store.ClaimAsync(row.Id, row.State, cancellationToken).ConfigureAwait(false);
        if (affected != 1)
        {
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (row with { State = NotificationStates.Sending, Attempts = row.Attempts + 1 }, message);
    }

    /// <summary>
    /// The code a row ends <c>suppressed</c> with, or null to send. Only quota warnings can be switched off by the
    /// organisation; invite and support-access mail always goes, unless the address itself is suppressed.
    /// </summary>
    private async Task<string?> SuppressionCodeAsync(NotificationRow row, Guid orgId, CancellationToken cancellationToken)
    {
        if (string.Equals(row.Template, NotificationTemplates.QuotaWarning, StringComparison.Ordinal)
            && await store.IsOptedOutAsync(orgId, NotificationPreferenceCategories.QuotaWarning, cancellationToken)
                .ConfigureAwait(false))
        {
            return CategoryOptedOutCode;
        }

        return await store.IsAddressSuppressedAsync(suppressions.HashAddress(row.RecipientEmail!), cancellationToken)
            .ConfigureAwait(false)
            ? AddressSuppressedCode
            : null;
    }

    private async Task FinishSuppressedAsync(
        NotificationRow row,
        string code,
        Guid orgId,
        ITenantScope scope,
        IReadOnlyList<INotificationLinkSource> sources,
        CancellationToken cancellationToken)
    {
        await store.SuppressAsync(row.Id, code, cancellationToken).ConfigureAwait(false);
        await ReleaseAsync(sources, orgId, row, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        EvidgateTelemetry.RecordNotificationSent(row.Template, NotificationStates.Suppressed);
        NotificationLog.Suppressed(logger, row.Id, row.Template, orgId, code);
    }

    /// <summary>The mail of one row, or the code it ends <c>failed</c> with; no retry can change either answer.</summary>
    private static async Task<(EmailMessage? Message, string? Failure)> ComposeAsync(
        NotificationRow row,
        Guid orgId,
        IReadOnlyList<INotificationLinkSource> sources,
        CancellationToken cancellationToken)
    {
        NotificationLink? link = null;
        if (NotificationTemplateCatalog.RequiresLink(row.Template))
        {
            var source = FindSource(sources, row.Template);
            if (source is null)
            {
                return (null, "link_unavailable");
            }

            link = await source.ResolveAsync(orgId, row.Parameters(), cancellationToken).ConfigureAwait(false);
            if (link.Link is null)
            {
                return (null, NotificationValidation.NormalizeCode(link.UnavailableReason, "link_unavailable"));
            }
        }

        try
        {
            var rendered = NotificationTemplateCatalog.Render(row.Template, row.Locale, row.Parameters(), link?.Link);
            var message = new EmailMessage
            {
                Recipient = row.RecipientEmail!,
                Subject = rendered.Subject,
                Text = rendered.Text,
                Html = rendered.Html,
            };
            return (message, null);
        }
        catch (Exception failure) when (failure is ArgumentException or FormatException)
        {
            return (null, "render_failed");
        }
    }

    private async Task RecordAsync(
        NotificationRow row,
        EmailSendResult result,
        Guid orgId,
        IReadOnlyList<INotificationLinkSource> sources,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var scope = await scopes.BeginAsync(orgId, null, false, cancellationToken).ConfigureAwait(false);
        var current = await store.LockAsync(row.Id, cancellationToken).ConfigureAwait(false);
        if (current is null || current.State != NotificationStates.Sending)
        {
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        switch (result.Outcome)
        {
            case EmailSendOutcome.Sent:
                await FinishSentAsync(current, result, orgId, now, scope, sources, cancellationToken).ConfigureAwait(false);
                return;
            case EmailSendOutcome.Permanent:
                await FinishPermanentAsync(current, result, orgId, scope, sources, cancellationToken).ConfigureAwait(false);
                return;
            default:
                await FinishRetryableAsync(current, result, orgId, scope, sources, cancellationToken).ConfigureAwait(false);
                return;
        }
    }

    private async Task FinishSentAsync(
        NotificationRow row,
        EmailSendResult result,
        Guid orgId,
        DateTimeOffset now,
        ITenantScope scope,
        IReadOnlyList<INotificationLinkSource> sources,
        CancellationToken cancellationToken)
    {
        var providerId = NotificationValidation.NormalizeProviderMessageId(result.ProviderMessageId);
        await store.MarkSentAsync(row.Id, providerId, now, cancellationToken).ConfigureAwait(false);
        await ReleaseAsync(sources, orgId, row, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        EvidgateTelemetry.RecordNotificationSent(row.Template, "sent");
        var recipientDomain = NotificationValidation.RecipientDomain(row.RecipientEmail);
        NotificationLog.Sent(
            logger,
            row.Id,
            row.Template,
            orgId,
            recipientDomain);
    }

    private async Task FinishPermanentAsync(
        NotificationRow row,
        EmailSendResult result,
        Guid orgId,
        ITenantScope scope,
        IReadOnlyList<INotificationLinkSource> sources,
        CancellationToken cancellationToken)
    {
        var code = NotificationValidation.NormalizeCode(result.ErrorCode, "provider_refused")!;
        await store.FailAsync(row.Id, code, cancellationToken).ConfigureAwait(false);
        await ReleaseAsync(sources, orgId, row, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        EvidgateTelemetry.RecordNotificationSent(row.Template, "failed");
        var recipientDomain = NotificationValidation.RecipientDomain(row.RecipientEmail);
        NotificationLog.Failed(
            logger,
            row.Id,
            row.Template,
            orgId,
            recipientDomain,
            code);
    }

    private async Task FinishRetryableAsync(
        NotificationRow row,
        EmailSendResult result,
        Guid orgId,
        ITenantScope scope,
        IReadOnlyList<INotificationLinkSource> sources,
        CancellationToken cancellationToken)
    {
        var code = NotificationValidation.NormalizeCode(result.ErrorCode, "provider_unavailable")!;
        var delay = BoundDelay(result.RetryAfter);
        if (row.Attempts < TaskQueueWriter.DefaultMaxAttempts)
        {
            await store.MarkPendingAsync(row.Id, code, cancellationToken).ConfigureAwait(false);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            throw new TaskRetryException(code, delay);
        }

        await store.MarkDeadLetterAsync(row.Id, code, cancellationToken).ConfigureAwait(false);
        await ReleaseAsync(sources, orgId, row, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        EvidgateTelemetry.RecordNotificationSent(row.Template, "dead_letter");
        EvidgateTelemetry.RecordNotificationDeadLetter();
        var recipientDomain = NotificationValidation.RecipientDomain(row.RecipientEmail);
        NotificationLog.DeadLettered(
            logger,
            row.Id,
            row.Template,
            orgId,
            recipientDomain,
            code,
            row.Attempts);
        throw new TaskRetryException(code, delay);
    }

    private async Task FinishFailedAsync(
        NotificationRow row,
        string code,
        Guid orgId,
        ITenantScope scope,
        IReadOnlyList<INotificationLinkSource> sources,
        string metricResult,
        string logCode,
        CancellationToken cancellationToken)
    {
        await store.FailAsync(row.Id, code, cancellationToken).ConfigureAwait(false);
        await ReleaseAsync(sources, orgId, row, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        EvidgateTelemetry.RecordNotificationSent(row.Template, metricResult);
        var recipientDomain = NotificationValidation.RecipientDomain(row.RecipientEmail);
        NotificationLog.Failed(
            logger,
            row.Id,
            row.Template,
            orgId,
            recipientDomain,
            logCode);
    }

    private async Task FinishDeadLetterAsync(
        NotificationRow row,
        string code,
        Guid orgId,
        ITenantScope scope,
        IReadOnlyList<INotificationLinkSource> sources,
        CancellationToken cancellationToken)
    {
        if (row.State == NotificationStates.Pending)
        {
            await store.PromoteToSendingAsync(row.Id, cancellationToken).ConfigureAwait(false);
        }

        await store.MarkDeadLetterAsync(row.Id, code, cancellationToken).ConfigureAwait(false);
        await ReleaseAsync(sources, orgId, row, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        EvidgateTelemetry.RecordNotificationSent(row.Template, "dead_letter");
        EvidgateTelemetry.RecordNotificationDeadLetter();
        var recipientDomain = NotificationValidation.RecipientDomain(row.RecipientEmail);
        NotificationLog.DeadLettered(
            logger,
            row.Id,
            row.Template,
            orgId,
            recipientDomain,
            code,
            row.Attempts);
    }

    private static async Task ReleaseAsync(
        IReadOnlyList<INotificationLinkSource> sources,
        Guid orgId,
        NotificationRow row,
        CancellationToken cancellationToken)
    {
        var source = FindSource(sources, row.Template);
        if (source is not null)
        {
            await source.ReleaseAsync(orgId, row.Parameters(), cancellationToken).ConfigureAwait(false);
        }
    }

    private static INotificationLinkSource? FindSource(
        IReadOnlyList<INotificationLinkSource> sources,
        string template)
    {
        foreach (var source in sources)
        {
            if (string.Equals(source.Template, template, StringComparison.Ordinal))
            {
                return source;
            }
        }

        return null;
    }

    private static TimeSpan BoundDelay(TimeSpan? retryAfter)
    {
        var floor = retryAfter ?? TimeSpan.Zero;
        if (floor < TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        return floor > MaxRetryDelay ? MaxRetryDelay : floor;
    }
}
