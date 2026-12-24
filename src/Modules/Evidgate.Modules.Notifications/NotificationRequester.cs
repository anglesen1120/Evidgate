using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Templates;

namespace Evidgate.Modules.Notifications;

/// <summary>
/// The one write path of a mail request: validates every field against the closed vocabularies, inserts the
/// notification on the caller's tenant transaction, and appends its outbox row only when the row was really inserted.
/// </summary>
internal sealed class NotificationRequester(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IOutboxWriter outbox,
    TimeProvider clock) : INotificationRequester
{
    internal const string SendTaskType = "notification.send";

    internal const string SendAggregate = "notification";

    internal const string OutboxKeyPrefix = "notification:";

    internal const int MaxKeyLength = 200;

    private const int MaxParamsBytes = 2048;

    private const string InsertSql = """
        insert into public.notification
          (id, org_id, notification_key, template, locale, recipient_email, params, expires_at)
        values
          (@id, @org_id, @notification_key, @template, @locale, @recipient_email, @paramsJson::jsonb, @expires_at)
        on conflict (org_id, notification_key) do nothing
        returning id
        """;

    private const string ExistingSql = """
        select template, recipient_email as RecipientEmail, id
          from public.notification
         where org_id = @org_id
           and notification_key = @notification_key
        """;

    private static readonly Dictionary<string, HashSet<string>> TemplateParameters = new(StringComparer.Ordinal)
    {
        [NotificationTemplates.Invite] = new(StringComparer.Ordinal)
        {
            NotificationParameters.OrganizationName,
            NotificationParameters.ExpiresAt,
            NotificationParameters.MembershipId,
            NotificationParameters.InviteVersion,
        },
        [NotificationTemplates.SupportGrant] = new(StringComparer.Ordinal)
        {
            NotificationParameters.OrganizationName,
            NotificationParameters.ExpiresAt,
        },
        [NotificationTemplates.SupportGrantRequested] = new(StringComparer.Ordinal)
        {
            NotificationParameters.OrganizationName,
            NotificationParameters.Scopes,
            NotificationParameters.ExpiresAt,
        },
        [NotificationTemplates.SupportGrantExpired] = new(StringComparer.Ordinal)
        {
            NotificationParameters.OrganizationName,
            NotificationParameters.ExpiresAt,
        },
        [NotificationTemplates.QuotaWarning] = new(StringComparer.Ordinal)
        {
            NotificationParameters.OrganizationName,
            NotificationParameters.ExpiresAt,
            NotificationParameters.Metric,
            NotificationParameters.UsedPercent,
            NotificationParameters.Period,
        },
    };

    public Task<Guid> EnqueueAsync(NotificationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var template = RequireTemplate(request.Template);
        var key = RequireKey(request.Key);
        var recipient = RequireRecipient(request.Recipient);
        var locale = NormalizeLocale(request.Locale);
        var parameters = CleanParameters(template, request.Parameters);
        var paramsJson = JsonSerializer.Serialize(parameters);
        if (Encoding.UTF8.GetByteCount(paramsJson) > MaxParamsBytes)
        {
            throw new ArgumentException("notification parameters exceed the stored size", nameof(request));
        }

        return InsertAsync(key, template, locale, recipient, paramsJson, request.UsefulUntil, cancellationToken);
    }

    private async Task<Guid> InsertAsync(
        string key,
        string template,
        string locale,
        string recipient,
        string paramsJson,
        DateTimeOffset? usefulUntil,
        CancellationToken cancellationToken)
    {
        var orgId = scopes.Require().OrgId;
        var id = Guid.CreateVersion7();
        var expiresAt = usefulUntil ?? clock.GetUtcNow().AddHours(24);

        var inserted = await db.QuerySingleOrDefaultAsync<Guid?>(
            InsertSql,
            new
            {
                id,
                org_id = orgId,
                notification_key = key,
                template,
                locale,
                recipient_email = recipient,
                paramsJson,
                expires_at = expiresAt,
            },
            cancellationToken).ConfigureAwait(false);

        if (inserted is { } newId)
        {
            var payload = JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["notification_id"] = newId,
            });
            await outbox.EnqueueAsync(
                SendTaskType,
                payload,
                SendAggregate,
                newId,
                OutboxKeyPrefix + key,
                cancellationToken).ConfigureAwait(false);
            return newId;
        }

        var existing = await db.QuerySingleOrDefaultAsync<ExistingRow>(
            ExistingSql,
            new { org_id = orgId, notification_key = key },
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("the notification key conflicted but no row holds it");

        // A replay names the same mail; a key reused for another one would drop it without a trace. A blanked
        // address can no longer be compared.
        if (existing.Template != template
            || (existing.RecipientEmail is { } stored && stored != recipient))
        {
            throw new InvalidOperationException($"the notification key '{key}' already belongs to another mail");
        }

        return existing.Id;
    }

    private sealed record ExistingRow(string Template, string? RecipientEmail, Guid Id);

    private static string RequireTemplate(string? template)
    {
        if (template is null || !TemplateParameters.ContainsKey(template))
        {
            throw new ArgumentException("notification template is not one of the known templates", nameof(template));
        }

        return template;
    }

    private static string RequireKey(string? key)
    {
        if (string.IsNullOrEmpty(key)
            || key.Length > MaxKeyLength
            || NotificationValidation.HasControlCharacter(key)
            || string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("notification key must be 1 to 200 characters without control characters", nameof(key));
        }

        return key;
    }

    private static string RequireRecipient(string? recipient)
    {
        if (!NotificationValidation.IsValidBareAddress(recipient))
        {
            throw new ArgumentException("notification recipient is not a bare email address", nameof(recipient));
        }

        return recipient!;
    }

    private static string NormalizeLocale(string? locale) => locale switch
    {
        "vi" => "vi",
        "en" => "en",
        _ => "en",
    };

    private static Dictionary<string, string> CleanParameters(
        string template,
        IReadOnlyDictionary<string, string>? parameters)
    {
        var cleaned = new Dictionary<string, string>(StringComparer.Ordinal);
        var allowed = TemplateParameters[template];
        foreach (var (name, value) in parameters ?? new Dictionary<string, string>())
        {
            if (!allowed.Contains(name))
            {
                throw new ArgumentException("notification parameter key is not allowed for this template", nameof(parameters));
            }

            var raw = value ?? string.Empty;
            if (NotificationValidation.InviteTokenShape().IsMatch(raw))
            {
                throw new ArgumentException("notification parameter must not carry a secret or link", nameof(parameters));
            }

            var clean = NotificationValidation.CleanValue(raw);
            if (NotificationValidation.InviteTokenShape().IsMatch(clean))
            {
                throw new ArgumentException("notification parameter must not carry a secret or link", nameof(parameters));
            }

            cleaned[name] = clean;
        }

        // A mail that cannot be rendered would fail every attempt, so the caller hears about it now.
        foreach (var name in NotificationTemplateCatalog.PrintedParameters(template))
        {
            if (!cleaned.TryGetValue(name, out var printed) || printed.Length == 0)
            {
                throw new ArgumentException("notification parameter required by the template is missing", nameof(parameters));
            }
        }

        return cleaned;
    }
}
