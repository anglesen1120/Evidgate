namespace Evidgate.Modules.Notifications.Contracts;

/// <summary>A rendered mail. It may carry a single-use secret, so it is never stored or logged.</summary>
public sealed class EmailMessage
{
    public required string Recipient { get; init; }

    public required string Subject { get; init; }

    public required string Text { get; init; }

    public required string Html { get; init; }

    /// <summary>
    /// The published mail settings revision this mail may be sent under, or null for whatever is active. A sender
    /// whose active revision differs refuses it as <c>configuration_changed</c> without calling the provider.
    /// </summary>
    public Guid? ConfigurationRevision { get; init; }

    public override string ToString() => nameof(EmailMessage);
}

/// <summary>What became of one send.</summary>
public enum EmailSendOutcome
{
    /// <summary>The provider accepted the message.</summary>
    Sent,

    /// <summary>Worth another attempt: the provider was busy, broken, slow or unreachable.</summary>
    Retryable,

    /// <summary>The provider refused this request; repeating it cannot help.</summary>
    Permanent,
}

/// <summary>The answer of <see cref="IEmailSender"/>.</summary>
/// <param name="Outcome">Which of the three.</param>
/// <param name="ProviderMessageId">The provider's id of an accepted message.</param>
/// <param name="ErrorCode">A fixed lower-case token for a refusal; never provider text.</param>
/// <param name="RetryAfter">The wait the provider asked for, when it asked.</param>
public sealed record EmailSendResult(
    EmailSendOutcome Outcome,
    string? ProviderMessageId = null,
    string? ErrorCode = null,
    TimeSpan? RetryAfter = null);

/// <summary>
/// The provider boundary. It makes one bounded attempt and neither stores nor logs the message. Call it with no
/// transaction open.
/// </summary>
public interface IEmailSender
{
    /// <param name="message">The rendered mail.</param>
    /// <param name="idempotencyKey">The same for every attempt at one mail, so the provider can drop a repeat.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    Task<EmailSendResult> SendAsync(EmailMessage message, string idempotencyKey, CancellationToken cancellationToken);
}
