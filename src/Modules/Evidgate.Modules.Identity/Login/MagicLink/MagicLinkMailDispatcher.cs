using System.Threading.Channels;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.Modules.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Identity.Login.MagicLink;

/// <summary>
/// The production sign-in link mail seam: a bounded in-memory queue drained by a small fixed set of senders. The
/// request only enqueues; a full queue drops the newest message, each send has its own timeout, and shutdown drains
/// briefly before dropping and counting what is left. No link or address is stored, and a lost message is never
/// retried: the visitor can request a new link.
/// </summary>
internal sealed partial class MagicLinkMailDispatcher : IHostedService, IMagicLinkMail, IDisposable
{
    internal const int QueueCapacity = 256;

    internal const int SenderCount = 4;

    internal static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);

    internal static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);

    private readonly ISignInLinkMailer? _mailer;
    private readonly TimeProvider _clock;
    private readonly ILogger<MagicLinkMailDispatcher> _logger;
    private readonly Channel<MagicLinkMail> _channel;
    private readonly CancellationTokenSource _hardStop = new();
    private Task _workers = Task.CompletedTask;
    private bool _disposed;

    public MagicLinkMailDispatcher(
        IServiceProvider services,
        TimeProvider clock,
        ILogger<MagicLinkMailDispatcher> logger)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);

        _mailer = services.GetService<ISignInLinkMailer>();
        _clock = clock;
        _logger = logger;
        _channel = Channel.CreateBounded<MagicLinkMail>(new BoundedChannelOptions(QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false,
        });
    }

    /// <inheritdoc />
    public ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken) =>
        _mailer is null ? ValueTask.FromResult(false) : _mailer.IsAvailableAsync(cancellationToken);

    /// <inheritdoc />
    public void Post(MagicLinkMail mail)
    {
        if (mail is null)
        {
            return;
        }

        if (!_channel.Writer.TryWrite(mail))
        {
            EvidgateTelemetry.RecordMagicLinkMail("dropped");
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Started here, not from a background body: a stop that follows at once must still find senders to drain.
        var hardStop = _hardStop.Token;
        var workers = new Task[SenderCount];
        for (var index = 0; index < workers.Length; index++)
        {
            workers[index] = Task.Run(() => WorkerAsync(hardStop), CancellationToken.None);
        }

        _workers = Task.WhenAll(workers);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _channel.Writer.TryComplete();

#pragma warning disable VSTHRD003 // These are this service's own senders, started in StartAsync.
        var drained = await Task.WhenAny(
            _workers,
            Task.Delay(DrainTimeout, _clock, cancellationToken)).ConfigureAwait(false);

        if (drained != _workers)
        {
            await _hardStop.CancelAsync().ConfigureAwait(false);
        }

        await _workers.ConfigureAwait(false);
#pragma warning restore VSTHRD003

        while (_channel.Reader.TryRead(out _))
        {
            EvidgateTelemetry.RecordMagicLinkMail("dropped");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // The container hands this one instance out under three registrations and disposes it once for each.
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _channel.Writer.TryComplete();
        _hardStop.Cancel();
        _hardStop.Dispose();
    }

    private async Task WorkerAsync(CancellationToken hardStop)
    {
        var reader = _channel.Reader;
        try
        {
            while (await reader.WaitToReadAsync(hardStop).ConfigureAwait(false))
            {
                while (reader.TryRead(out var mail))
                {
                    await SendOneAsync(mail, hardStop).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (hardStop.IsCancellationRequested)
        {
        }
    }

    private async Task SendOneAsync(MagicLinkMail mail, CancellationToken hardStop)
    {
        if (hardStop.IsCancellationRequested)
        {
            EvidgateTelemetry.RecordMagicLinkMail("dropped");
            return;
        }

        var mailer = _mailer;
        if (mailer is null || !Uri.TryCreate(mail.Link, UriKind.Absolute, out var link))
        {
            EvidgateTelemetry.RecordMagicLinkMail("failed");
            return;
        }

        using var timeout = new CancellationTokenSource(SendTimeout, _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, hardStop);
        try
        {
            var outcome = await mailer
                .SendAsync(mail.Recipient, mail.Locale, link, linked.Token)
                .ConfigureAwait(false);

            EvidgateTelemetry.RecordMagicLinkMail(outcome switch
            {
                SignInLinkMailOutcome.Sent => "sent",
                SignInLinkMailOutcome.Suppressed => "suppressed",
                _ => "failed",
            });
        }
        catch (OperationCanceledException) when (hardStop.IsCancellationRequested)
        {
            EvidgateTelemetry.RecordMagicLinkMail("dropped");
        }
        catch (Exception exception)
        {
            EvidgateTelemetry.RecordMagicLinkMail("failed");
            LogSendFailed(exception.GetType().Name);
        }
    }

    [LoggerMessage(
        EventId = 2484,
        Level = LogLevel.Warning,
        Message = "Magic-link mail send failed ({ExceptionType}); the link was not delivered")]
    private partial void LogSendFailed(string exceptionType);
}
