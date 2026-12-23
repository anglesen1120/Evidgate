namespace Evidgate.Modules.Notifications.Contracts;

/// <summary>One mail a feature asks for.</summary>
/// <param name="Key">The business identity of the mail: one row per organisation and key, however often it is asked for.</param>
/// <param name="Template">One of <see cref="NotificationTemplates"/>.</param>
/// <param name="Recipient">One bare address.</param>
/// <param name="Locale">The recipient's language, <c>vi</c> or <c>en</c>; anything else is <c>en</c>.</param>
/// <param name="Parameters">Allowlisted scalars (<see cref="NotificationParameters"/>). Never a secret or a link.</param>
/// <param name="UsefulUntil">After this instant the mail is not sent; 24 hours from now when null.</param>
public sealed record NotificationRequest(
    string Key,
    string Template,
    string Recipient,
    string? Locale,
    IReadOnlyDictionary<string, string> Parameters,
    DateTimeOffset? UsefulUntil = null)
{
    /// <summary>Keeps the address out of any log that formats the request.</summary>
    public override string ToString() => $"{nameof(NotificationRequest)}({Template})";
}

/// <summary>The one way a feature sends mail: it records the request, and the worker sends it.</summary>
public interface INotificationRequester
{
    /// <summary>
    /// Writes the notification row and its outbox row on the caller's tenant transaction, so a rollback leaves
    /// neither. A second request with the same key changes nothing.
    /// </summary>
    /// <returns>The id of the row that holds the key.</returns>
    Task<Guid> EnqueueAsync(NotificationRequest request, CancellationToken cancellationToken);
}

/// <summary>The deployment's mail switch, off unless the operator turns it on.</summary>
public interface INotificationDeliverySettings
{
    bool EmailEnabled { get; }
}
