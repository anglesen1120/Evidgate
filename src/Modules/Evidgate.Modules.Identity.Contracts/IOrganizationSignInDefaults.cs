namespace Evidgate.Modules.Identity.Contracts;

/// <summary>
/// The sign-in values a new organization starts with, set by platform staff. Tenancy's <c>CreateOrganization</c>
/// copies them into the organization row when it creates it; the row is the only thing sign-in ever reads, so a
/// later change here never reaches an existing organization.
/// </summary>
public interface IOrganizationSignInDefaults
{
    /// <summary>
    /// Whether a new organization starts with e-mail (magic-link) sign-in on: the published value in force now;
    /// when it cannot be read, the last value this process applied; when there never was one, true.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    ValueTask<bool> MagicLinkEnabledAsync(CancellationToken cancellationToken);
}
