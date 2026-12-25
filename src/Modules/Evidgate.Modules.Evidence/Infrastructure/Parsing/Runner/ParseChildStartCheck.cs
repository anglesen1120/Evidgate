using System.Globalization;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Evidence.Infrastructure.Parsing.Runner;

/// <summary>
/// Why the Worker's start check refused the boot: the parse child is missing or cannot run, so an uploaded report
/// would be stored and never read. The host maps it to its own exit code with one line; the message carries the
/// reason and the child path and nothing a caller supplied.
/// </summary>
internal sealed class ParseChildUnavailableException : Exception
{
    /// <summary>Creates the refusal.</summary>
    /// <param name="reason">Why the child cannot run (a failure kind and exit code, or "missing").</param>
    /// <param name="childPath">The absolute child assembly path the check tried.</param>
    public ParseChildUnavailableException(string reason, string childPath)
        : base($"{reason} (child path: {childPath})")
    {
        Reason = reason;
        ChildPath = childPath;
    }

    /// <summary>Why the child cannot run.</summary>
    public string Reason { get; }

    /// <summary>The absolute child assembly path the check tried.</summary>
    public string ChildPath { get; }

    /// <summary>
    /// The refusal inside <paramref name="exception"/>, if any. The host wraps a failing hosted-service start in an
    /// <see cref="AggregateException"/>, so the boot path looks through the wrappers.
    /// </summary>
    /// <param name="exception">The exception the host start threw.</param>
    /// <returns>The refusal, or <see langword="null"/> when the failure is something else.</returns>
    public static ParseChildUnavailableException? FindIn(Exception? exception) => exception switch
    {
        null => null,
        ParseChildUnavailableException refusal => refusal,
        AggregateException aggregate => aggregate.InnerExceptions
            .Select(FindIn)
            .FirstOrDefault(found => found is not null),
        _ => FindIn(exception.InnerException),
    };
}

/// <summary>
/// Runs one minimal JUnit document through the <see cref="IParseRunner"/> before the task queue and the health probe
/// start, so a Worker whose parse child cannot run never becomes ready. A failed run is tried again, because a slow
/// host is not a missing child. Only this check ends the process; a later child failure is a retried task.
/// </summary>
internal sealed partial class ParseChildStartCheck : IHostedService
{
    /// <summary>How many times the check runs the probe before it gives up.</summary>
    internal const int Attempts = 3;

    /// <summary>The pause between two attempts.</summary>
    internal static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(2);

    // The smallest valid JUnit report: it passes the same XML profile a customer report does.
    private static readonly byte[] ProbeReport = Encoding.UTF8.GetBytes("<testsuite/>");

    private const long ProbeMaxBytes = 64 * 1024;

    private readonly IParseRunner runner;
    private readonly IOptions<ParseRunnerOptions> options;
    private readonly ILogger<ParseChildStartCheck> logger;
    private readonly TimeProvider timeProvider;

    /// <summary>Creates the check.</summary>
    /// <param name="runner">The runner the Worker will parse with.</param>
    /// <param name="options">The bound parse options, read for the child path.</param>
    /// <param name="logger">Where attempt failures and the ready line go.</param>
    /// <param name="timeProvider">The clock the retry pause waits on.</param>
    public ParseChildStartCheck(
        IParseRunner runner,
        IOptions<ParseRunnerOptions> options,
        ILogger<ParseChildStartCheck> logger,
        TimeProvider timeProvider)
    {
        this.runner = runner;
        this.options = options;
        this.logger = logger;
        this.timeProvider = timeProvider;
    }

    /// <summary>The pause between attempts; a test sets it to zero.</summary>
    internal TimeSpan RetryDelay { get; init; } = DefaultRetryDelay;

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var child = ChildCommandLine.ResolveChildAssembly(options.Value.ChildPath, AppContext.BaseDirectory);

        if (!File.Exists(child))
        {
            throw new ParseChildUnavailableException("the child assembly is missing", child);
        }

        var reason = string.Empty;

        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            if (attempt > 1)
            {
                await Task.Delay(RetryDelay, timeProvider, cancellationToken).ConfigureAwait(false);
            }

            reason = await TryOnceAsync(attempt, cancellationToken).ConfigureAwait(false);

            if (reason.Length == 0)
            {
                LogReady(logger, child);
                return;
            }
        }

        throw new ParseChildUnavailableException(reason, child);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs the probe once and returns an empty string on success, otherwise why it failed.</summary>
    private async Task<string> TryOnceAsync(int attempt, CancellationToken cancellationToken)
    {
        try
        {
            await using var input = new MemoryStream(ProbeReport, writable: false);
            var result = await runner
                .RunAsync(new ParseRunRequest(ParseRunnerProfile.Xml, ProbeMaxBytes, "application/xml", input), cancellationToken)
                .ConfigureAwait(false);

            if (result is not ParseRunFailed failed)
            {
                return string.Empty;
            }

            var exit = failed.ChildExitCode is { } code ? code.ToString(CultureInfo.InvariantCulture) : "none";
            var reason = $"the probe report did not parse: {failed.Failure}, child exit {exit}";
            LogAttemptFailed(logger, attempt, Attempts, reason, failed.StderrExcerpt);

            return reason;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The runner could not prepare the run's temp directory: the same refusal as a failed run.
            var reason = $"the probe run threw {exception.GetType().Name}";
            LogAttemptFailed(logger, attempt, Attempts, reason, exception.Message);

            return reason;
        }
    }

    [LoggerMessage(
        EventId = 2456,
        Level = LogLevel.Warning,
        Message = "parse child start check attempt {Attempt} of {Attempts} failed: {Reason}; stderr: {StderrExcerpt}")]
    private static partial void LogAttemptFailed(
        ILogger logger,
        int attempt,
        int attempts,
        string reason,
        string? stderrExcerpt);

    [LoggerMessage(
        EventId = 2457,
        Level = LogLevel.Information,
        Message = "parse child start check passed: reports will be read by {ChildPath}")]
    private static partial void LogReady(ILogger logger, string childPath);
}
