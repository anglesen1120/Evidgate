namespace Evidgate.Modules.Identity.Domain;

/// <summary>
/// The organization's Entra tenant allow list (<c>organization.allowed_entra_tenant_ids</c>):
/// the tenants whose members may sign in to that organization and bind an invite into it.
/// </summary>
/// <remarks>
/// <para>
/// A tenant admin controls its users' e-mail addresses, so the tenant, never the domain, is the
/// trust boundary for <c>entra</c> identities. A NULL or empty list lists no tenant and admits
/// nobody: an organization that has not named its Entra tenant must not open to every tenant
/// that can authenticate against the multi-tenant app registration.
/// </para>
/// <para>
/// The comparison is <see cref="Guid"/> equality: the stored ids and the validated token's
/// <c>tid</c> are both UUID values, so letter case or canonical formatting never decides it.
/// </para>
/// </remarks>
internal static class EntraTenantAllowlist
{
    /// <summary>
    /// True only when <paramref name="allowed"/> holds <paramref name="tenantId"/>; a null or
    /// empty list, or a null tenant id, admits nobody.
    /// </summary>
    /// <param name="allowed">The org's <c>allowed_entra_tenant_ids</c>, as stored.</param>
    /// <param name="tenantId">The verified token's <c>tid</c>, or null when it carried none.</param>
    public static bool Admits(Guid[]? allowed, Guid? tenantId) =>
        tenantId is { } tenant && allowed is { Length: > 0 } && Array.IndexOf(allowed, tenant) >= 0;
}
