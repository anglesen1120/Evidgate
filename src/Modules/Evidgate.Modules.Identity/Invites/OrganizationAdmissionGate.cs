using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Identity.Domain;

namespace Evidgate.Modules.Identity.Invites;

/// <summary>
/// The per-organization admission gates a pending invite must pass inside the org's own
/// transaction, after the org row lock is taken: the Google domain allow list for a
/// <c>google</c> identity and the Entra tenant allow list for an <c>entra</c> identity.
/// </summary>
/// <remarks>
/// Both lists live on the <c>organization</c> row the seat check has just locked (the read is
/// part of that locked critical section, so a concurrent edit of either list cannot slip
/// between the check and the bind). A refusal leaves the row <c>pending</c> and the other
/// candidate orgs of the same call still bind.
/// </remarks>
internal static class OrganizationAdmissionGate
{
    /// <summary>
    /// True when the organization admits this identity: the domain gate applies to a
    /// <c>google</c> identity only and the tenant gate to an <c>entra</c> identity only; a
    /// provider with neither gate is not restricted here.
    /// </summary>
    /// <param name="db">The Dapper path over the org's open tenant transaction.</param>
    /// <param name="orgId">The org whose allow lists are read.</param>
    /// <param name="domainGated">Whether the Google domain allow list applies.</param>
    /// <param name="email">The normalised verified address.</param>
    /// <param name="entraGated">Whether the Entra tenant allow list applies.</param>
    /// <param name="entraTenantId">The verified token's <c>tid</c>, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public static async ValueTask<bool> AdmitsAsync(
        ITenantDb db,
        Guid orgId,
        bool domainGated,
        string email,
        bool entraGated,
        Guid? entraTenantId,
        CancellationToken cancellationToken)
    {
        if (!domainGated && !entraGated)
        {
            return true;
        }

        var organization = await db
            .QuerySingleOrDefaultAsync<OrganizationAllowlistRow>(
                """
                select allowed_email_domains, allowed_entra_tenant_ids
                  from public.organization
                 where id = @org_id
                """,
                new { org_id = orgId },
                cancellationToken).ConfigureAwait(false);

        if (domainGated && !EmailDomainAllowlist.Admits(organization?.AllowedEmailDomains, email))
        {
            return false;
        }

        return !entraGated || EntraTenantAllowlist.Admits(organization?.AllowedEntraTenantIds, entraTenantId);
    }

    /// <summary>
    /// The two <c>organization</c> allow-list columns, bound by property name
    /// (<c>MatchNamesWithUnderscores</c>): <c>text[]</c> through the tenant path's
    /// <c>StringArrayTypeHandler</c> and <c>uuid[]</c> natively.
    /// </summary>
    /// <param name="AllowedEmailDomains">The Google domain allow list, or null.</param>
    /// <param name="AllowedEntraTenantIds">The Entra tenant allow list, or null.</param>
    private sealed record OrganizationAllowlistRow(string[]? AllowedEmailDomains, Guid[]? AllowedEntraTenantIds);
}
