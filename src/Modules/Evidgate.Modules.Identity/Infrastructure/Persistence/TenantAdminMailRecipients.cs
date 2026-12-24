using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Identity.Contracts;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Identity.Infrastructure.Persistence;

/// <summary>
/// The tenant administrators a support mail is addressed to, read through the definer that can reach the account
/// language without giving the app role the user table. Only the count of recipients past the cap is logged.
/// </summary>
internal sealed partial class TenantAdminMailRecipients(
    ITenantDb db,
    ILogger<TenantAdminMailRecipients> logger) : ITenantAdminMailRecipients
{
    private const string ReadSql =
        """
        select membership_id as MembershipId, email as Email, locale as Locale,
               organization_name as OrganizationName, total as Total
          from evidgate.tenant_admin_mail_recipients(@limit)
        """;

    /// <inheritdoc />
    public async Task<TenantAdminMailList> ListAsync(CancellationToken cancellationToken = default)
    {
        var rows = await db.QueryAsync<RecipientRow>(
            ReadSql,
            new { limit = ITenantAdminMailRecipients.MaxRecipients + 1 },
            cancellationToken).ConfigureAwait(false);

        if (rows.Count == 0)
        {
            return new TenantAdminMailList(string.Empty, []);
        }

        var total = rows[0].Total;
        var recipients = rows
            .Take(ITenantAdminMailRecipients.MaxRecipients)
            .Select(row => new TenantAdminMailRecipient(row.MembershipId, row.Email, row.Locale))
            .ToList();

        var omitted = total - recipients.Count;
        if (omitted > 0)
        {
            LogOmitted(omitted);
        }

        return new TenantAdminMailList(rows[0].OrganizationName, recipients);
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "tenant administrator mail recipients omitted: {OmittedCount}")]
    private partial void LogOmitted(long omittedCount);

    private sealed class RecipientRow
    {
        public Guid MembershipId { get; set; }

        public string Email { get; set; } = string.Empty;

        public string Locale { get; set; } = "en";

        public string OrganizationName { get; set; } = string.Empty;

        public long Total { get; set; }
    }
}
