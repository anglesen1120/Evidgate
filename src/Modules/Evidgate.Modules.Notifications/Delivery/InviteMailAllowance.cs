using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Notifications.Contracts;

namespace Evidgate.Modules.Notifications.Delivery;

/// <summary>
/// The invite-mail cap: three mails per invited address and fifty per organisation in 24 hours. The count and the
/// row are one database function on the caller's tenant transaction, so a rollback gives the slot back and parallel
/// requests cannot pass either cap. False means the caller files no mail; the invite itself still stands.
/// </summary>
/// <param name="db">The caller's ambient tenant transaction.</param>
internal sealed class InviteMailAllowance(ITenantDb db) : IInviteMailAllowance
{
    private const string AdmitSql = "select evidgate.invite_mail_admit(@recipient)";

    /// <inheritdoc />
    public async Task<bool> TryReserveAsync(string recipient, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipient);

        return await db.ScalarAsync<bool>(
            AdmitSql,
            new { recipient },
            cancellationToken).ConfigureAwait(false);
    }
}
