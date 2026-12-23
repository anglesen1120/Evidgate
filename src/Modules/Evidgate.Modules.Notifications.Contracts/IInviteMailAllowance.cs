namespace Evidgate.Modules.Notifications.Contracts;

/// <summary>The cap on invite mail: a few per invited address and per organisation in 24 hours.</summary>
public interface IInviteMailAllowance
{
    /// <summary>
    /// Admits one invite mail on the caller's tenant transaction, so a rollback gives it back. False when a cap is
    /// reached: the invite still stands, and the caller files no mail.
    /// </summary>
    Task<bool> TryReserveAsync(string recipient, CancellationToken cancellationToken);
}
