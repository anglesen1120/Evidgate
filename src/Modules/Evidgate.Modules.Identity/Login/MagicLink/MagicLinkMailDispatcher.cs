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
internal sealed partial class MagicLinkMailDispatcher : BackgroundService, IMagicLinkMail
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
    public bool IsAvailable => _mailer is { IsAvailable: true };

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
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var workers = new Task[SenderCount];
        for (var index = 0; index < workers.Length; index++)
        {
            workers[index] = Task.Run(WorkerAsync, CancellationToken.None);
        }

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        _channel.Writer.TryComplete();

        var all = Task.WhenAll(workers);
        var drained = await Task.WhenAny(
            all,
            Task.Delay(DrainTimeout, _clock, CancellationToken.None)).ConfigureAwait(false);

        if (drained != all)
        {
            await _hardStop.CancelAsync().ConfigureAwait(false);
        }

        try
        {
            await all.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        while (_channel.Reader.TryRead(out _))
        {
            EvidgateTelemetry.RecordMagicLinkMail("dropped");
        }
    }

    /// <inheritdoc />
    public override void Dispose()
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
        base.Dispose();
    }

    private async Task WorkerAsync()
    {
        var reader = _channel.Reader;
        try
        {
            while (await reader.WaitToReadAsync(_hardStop.Token).ConfigureAwait(false))
            {
                while (reader.TryRead(out var mail))
                {
                    await SendOneAsync(mail).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (_hardStop.IsCancellationRequested)
        {
        }
    }

    private async Task SendOneAsync(MagicLinkMail mail)
    {
        if (_hardStop.IsCancellationRequested)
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
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, _hardStop.Token);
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
        catch (OperationCanceledException) when (_hardStop.IsCancellationRequested)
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
