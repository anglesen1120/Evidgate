namespace Evidgate.Modules.Notifications.Contracts;

/// <summary>What happened to one sign-in link mail.</summary>
public enum SignInLinkMailOutcome
{
    Sent,

    /// <summary>The address is suppressed; the provider was not called.</summary>
    Suppressed,

    Failed,
}

/// <summary>
/// Mail whose link is a credential held in memory only: checked, rendered and sent in one call, with nothing stored.
/// A feature that can file the request and send it later uses <see cref="INotificationRequester"/>.
/// </summary>
public interface ISignInLinkMailer
{
    /// <summary>False while mail is off or no sender (deployment or published) can send or check suppression.</summary>
    ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken);

    /// <summary>One attempt, no retry. Never logs the address or the link.</summary>
    Task<SignInLinkMailOutcome> SendAsync(string recipient, string locale, Uri link, CancellationToken cancellationToken);
}
