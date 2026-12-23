using Evidgate.BuildingBlocks.Persistence.Tenancy;

namespace Evidgate.Modules.Notifications.Delivery;

/// <summary>
/// The statements one send attempt makes, always on the caller's ambient tenant scope. Each call is short and
/// answers only what the handler needs to decide the next state.
/// </summary>
internal sealed class NotificationStore(ITenantDb db)
{
    private const string SelectForUpdateSql = """
        select id, org_id, notification_key, template, locale, recipient_email,
               params::text as params_json, state, attempts, provider_message_id,
               last_error_code, expires_at, created_at
          from public.notification
         where id = @id
           for update
        """;

    private const string ClaimSql = """
        update public.notification
           set state = 'sending',
               attempts = attempts + 1
         where id = @id
           and state = @state
        """;

    private const string PromoteToSendingSql = """
        update public.notification
           set state = 'sending'
         where id = @id
           and state = 'pending'
        """;

    private const string FailSql = """
        update public.notification
           set state = 'failed',
               last_error_code = @code
         where id = @id
           and state in ('pending', 'sending')
        """;

    private const string SentSql = """
        update public.notification
           set state = 'sent',
               provider_message_id = @provider_message_id,
               sent_at = @sent_at,
               last_error_code = null
         where id = @id
           and state = 'sending'
        """;

    private const string PendingSql = """
        update public.notification
           set state = 'pending',
               last_error_code = @code
         where id = @id
           and state = 'sending'
        """;

    private const string DeadLetterSql = """
        update public.notification
           set state = 'dead_letter',
               last_error_code = @code
         where id = @id
           and state = 'sending'
        """;

    private const string SuppressSql = """
        update public.notification
           set state = 'suppressed',
               last_error_code = @code
         where id = @id
           and state in ('pending', 'sending')
        """;

    private const string OptedOutSql = """
        select exists (
          select 1
            from public.notification_preference
           where org_id = @org_id
             and category = @category
             and not enabled)
        """;

    internal Task<bool> IsAddressSuppressedAsync(byte[] addressHash, CancellationToken cancellationToken) =>
        db.ScalarAsync<bool>(
            EmailSuppressions.IsSuppressedSql,
            new { address_hash = addressHash },
            cancellationToken);

    internal Task<bool> IsOptedOutAsync(Guid orgId, string category, CancellationToken cancellationToken) =>
        db.ScalarAsync<bool>(OptedOutSql, new { org_id = orgId, category }, cancellationToken);

    internal Task<int> SuppressAsync(Guid id, string code, CancellationToken cancellationToken) =>
        db.ExecuteAsync(SuppressSql, new { id, code }, cancellationToken);

    internal Task<NotificationRow?> LockAsync(Guid id, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<NotificationRow>(SelectForUpdateSql, new { id }, cancellationToken);

    internal Task<int> ClaimAsync(Guid id, string fromState, CancellationToken cancellationToken) =>
        db.ExecuteAsync(ClaimSql, new { id, state = fromState }, cancellationToken);

    internal Task<int> PromoteToSendingAsync(Guid id, CancellationToken cancellationToken) =>
        db.ExecuteAsync(PromoteToSendingSql, new { id }, cancellationToken);

    internal Task<int> FailAsync(Guid id, string code, CancellationToken cancellationToken) =>
        db.ExecuteAsync(FailSql, new { id, code }, cancellationToken);

    internal Task<int> MarkSentAsync(
        Guid id,
        string? providerMessageId,
        DateTimeOffset sentAt,
        CancellationToken cancellationToken) =>
        db.ExecuteAsync(
            SentSql,
            new { id, provider_message_id = providerMessageId, sent_at = sentAt },
            cancellationToken);

    internal Task<int> MarkPendingAsync(Guid id, string code, CancellationToken cancellationToken) =>
        db.ExecuteAsync(PendingSql, new { id, code }, cancellationToken);

    internal Task<int> MarkDeadLetterAsync(Guid id, string code, CancellationToken cancellationToken) =>
        db.ExecuteAsync(DeadLetterSql, new { id, code }, cancellationToken);
}
