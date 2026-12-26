using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Evidence.Infrastructure.Parsing.Runner;

/// <summary>
/// Writes one line at Worker start when <c>EVIDGATE__PARSE__OUTOFPROCESS</c> is false: that is the rollback, and
/// with it no parse child runs, so an uploaded report is stored and never read. The operator who set it must see
/// that in the log instead of finding it from a customer.
/// </summary>
internal sealed partial class ParseReadingDisabledNotice : IHostedService
{
    private readonly ILogger<ParseReadingDisabledNotice> logger;

    /// <summary>Creates the notice.</summary>
    /// <param name="logger">Where the line goes.</param>
    public ParseReadingDisabledNotice(ILogger<ParseReadingDisabledNotice> logger) => this.logger = logger;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        LogDisabled(logger);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(
        EventId = 2455,
        Level = LogLevel.Warning,
        Message = "Uploaded reports are stored and will not be read: EVIDGATE__PARSE__OUTOFPROCESS is false, so this Worker runs no parse child.")]
    private static partial void LogDisabled(ILogger logger);
}
