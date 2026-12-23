using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Identity.Operators;

namespace Evidgate.Modules.Identity.Application;

/// <summary>
/// The tenant's own side of the <c>support_access</c> security events: a member approving or revoking a grant.
/// Written in the request's transaction, so the event exists exactly when the change does. Closed fields only.
/// </summary>
internal static class SupportAccessEvents
{
    internal const string Approved = "approved";

    internal const string Revoked = "revoked";

    private const string Insert =
        """
        insert into public.security_event (id, org_id, type, severity, actor, details, request_id)
        values (@id, @org_id, 'support_access', 'warning',
                jsonb_build_object('kind', 'user', 'id', @user_id::text),
                jsonb_build_object('action', @action::text, 'grant_id', @grant_id::text),
                @request_id)
        """;

    internal static Task RecordAsync(
        ITenantDb db, Guid orgId, Guid userId, string action, Guid grantId, CancellationToken cancellationToken) =>
        db.ExecuteAsync(
            Insert,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                user_id = userId,
                action,
                grant_id = grantId,
                request_id = SupportRequestIds.RequestId,
            },
            cancellationToken);
}
