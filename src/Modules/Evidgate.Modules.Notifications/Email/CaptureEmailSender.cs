using System.Globalization;
using Evidgate.Modules.Notifications.Contracts;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Notifications.Email;

/// <summary>One message the development sender accepted; held in memory only for tests in that environment.</summary>
internal sealed record CapturedEmail(EmailMessage Message, string IdempotencyKey)
{
    public override string ToString() => nameof(CapturedEmail);
}

/// <summary>
/// The development sender: keeps the last few mails in memory so local flows can assert them. Nothing leaves the
/// process, and the log line says only that a mail was captured: no recipient, subject, body or link.
/// </summary>
internal sealed partial class CaptureEmailSender(ILogger<CaptureEmailSender> logger, IMailSenderResolver resolver) : IEmailSender
{
    internal const int Capacity = 50;

    private readonly object _gate = new();
    private readonly Queue<CapturedEmail> _captured = new();
    private long _sequence;

    /// <summary>The most recent captured mails, oldest first.</summary>
    internal IReadOnlyList<CapturedEmail> Captured
    {
        get
        {
            lock (_gate)
            {
                return _captured.ToArray();
            }
        }
    }

    /// <summary>Forgets every captured mail.</summary>
    internal void Clear()
    {
        lock (_gate)
        {
            _captured.Clear();
        }
    }

    /// <inheritdoc />
    public async Task<EmailSendResult> SendAsync(
        EmailMessage message,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrEmpty(idempotencyKey);
        cancellationToken.ThrowIfCancellationRequested();

        if (message.ConfigurationRevision is not null)
        {
            var resolution = await resolver
                .ResolveAsync(message.ConfigurationRevision, cancellationToken)
                .ConfigureAwait(false);
            if (resolution.Binding is null && resolution.Permanent)
            {
                return new EmailSendResult(EmailSendOutcome.Permanent, ErrorCode: resolution.FailureCode);
            }
        }

        var sequence = Interlocked.Increment(ref _sequence);
        lock (_gate)
        {
            if (_captured.Count == Capacity)
            {
                _captured.Dequeue();
            }

            _captured.Enqueue(new CapturedEmail(message, idempotencyKey));
        }

        LogCaptured(logger);

        var providerId = string.Create(CultureInfo.InvariantCulture, $"capture-{sequence}");
        return new EmailSendResult(EmailSendOutcome.Sent, providerId);
    }

    [LoggerMessage(EventId = 2810, Level = LogLevel.Information, Message = "development email captured")]
    private static partial void LogCaptured(ILogger logger);
}
