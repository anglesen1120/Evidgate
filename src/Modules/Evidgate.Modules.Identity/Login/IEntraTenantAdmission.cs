namespace Evidgate.Modules.Identity.Login;

/// <summary>
/// The Entra sign-in policy seam over <c>evidgate_resolve.entra_tenant_admits_user</c>: whether the
/// account may sign in from a given tenant.
/// </summary>
/// <remarks>
/// The answer is true only when the user holds an active membership in at least one non-deleted
/// organization and every such organization lists the tenant; a null tenant id is refused without a
/// query. The route answers the same 403 <c>no_membership</c> as no membership at all, so a refusal
/// reveals nothing about which organizations exist or list what.
/// </remarks>
internal interface IEntraTenantAdmission
{
    /// <summary>True when every organization the user is an active member of lists <paramref name="tenantId"/>.</summary>
    /// <param name="userId">The signed-in account.</param>
    /// <param name="tenantId">The validated token's <c>tid</c>, or null.</param>
    /// <param name="cancellationToken">Request abort.</param>
    ValueTask<bool> AdmitsAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken);
}
