namespace Evidgate.Modules.Identity.Contracts;

/// <summary>One active tenant administrator who gets an organization mail.</summary>
/// <param name="MembershipId">The administrator's membership: stable for one person in one organization.</param>
/// <param name="Email">The address the membership was invited under; personal data, never logged.</param>
/// <param name="Locale">The account's preferred language, <c>vi</c> or <c>en</c>, and <c>en</c> when unset.</param>
public sealed record TenantAdminMailRecipient(Guid MembershipId, string Email, string Locale);

/// <summary>The administrators to mail, with the organization name every such mail prints.</summary>
/// <param name="OrganizationName">The current organization's name.</param>
/// <param name="Recipients">
/// Active tenant administrators, oldest membership first, at most <see cref="ITenantAdminMailRecipients.MaxRecipients"/>.
/// </param>
public sealed record TenantAdminMailList(string OrganizationName, IReadOnlyList<TenantAdminMailRecipient> Recipients);

/// <summary>Who of the current organization is told about an event that concerns the organization itself.</summary>
public interface ITenantAdminMailRecipients
{
    /// <summary>One event mails at most this many administrators; the others are only counted in a log line.</summary>
    const int MaxRecipients = 20;

    /// <summary>
    /// Reads the list on the caller's tenant transaction. The recipients are empty when the organization has no
    /// active administrator, and then the name is empty too.
    /// </summary>
    Task<TenantAdminMailList> ListAsync(CancellationToken cancellationToken = default);
}
