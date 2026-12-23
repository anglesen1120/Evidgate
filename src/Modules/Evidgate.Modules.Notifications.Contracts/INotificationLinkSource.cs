namespace Evidgate.Modules.Notifications.Contracts;

/// <summary>A link to put in one mail, or why there is none to give.</summary>
public sealed class NotificationLink
{
    private NotificationLink(Uri? link, string? unavailableReason)
    {
        Link = link;
        UnavailableReason = unavailableReason;
    }

    public Uri? Link { get; }

    /// <summary>A fixed lower-case token, stored as the notification's error code.</summary>
    public string? UnavailableReason { get; }

    public static NotificationLink Ready(Uri link) => new(link, null);

    public static NotificationLink Unavailable(string reason) => new(null, reason);

    public override string ToString() => nameof(NotificationLink);
}

/// <summary>
/// Owned by the feature whose mail carries a secret link: it says at send time whether the link still works and
/// renders it, so the secret never enters the notification row. Both calls run in the caller's tenant transaction.
/// </summary>
public interface INotificationLinkSource
{
    /// <summary>The template this source serves.</summary>
    string Template { get; }

    Task<NotificationLink> ResolveAsync(
        Guid orgId,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken);

    /// <summary>Deletes the secret behind the link; called in the transaction that ends the notification.</summary>
    Task ReleaseAsync(
        Guid orgId,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken);
}
