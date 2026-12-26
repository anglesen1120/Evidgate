using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Healing.Application;

internal sealed partial class HealingLlmGateway
{
    /// <summary>The structured record of a reservation that could not be released (the project only).</summary>
    /// <param name="exception">The release failure.</param>
    /// <param name="projectId">The project whose estimate stays counted until the period resets.</param>
    [LoggerMessage(
        EventId = 8610,
        Level = LogLevel.Error,
        Message = "Healing LLM budget reservation could not be released; it stays counted until the period resets (project={ProjectId})")]
    private partial void LogReleaseFailed(Exception exception, Guid projectId);

    /// <summary>The structured record of a settlement whose outcome is unknown; the hold stays counted.</summary>
    /// <param name="exception">The connection-level failure.</param>
    /// <param name="projectId">The project whose estimate stays counted until the period resets.</param>
    [LoggerMessage(
        EventId = 8611,
        Level = LogLevel.Error,
        Message = "Healing LLM settlement outcome unknown; the reservation is kept counted until the period resets (project={ProjectId})")]
    private partial void LogSettlementUnknown(Exception exception, Guid projectId);

    /// <summary>The structured record of a settlement the reaper or another path already superseded (project only).</summary>
    /// <param name="projectId">The project whose credit reserve was already settled.</param>
    /// <param name="callId">The call whose settlement was superseded.</param>
    [LoggerMessage(
        EventId = 8614,
        Level = LogLevel.Warning,
        Message = "Healing LLM AI credit reserve was already settled before this call; the recorded outcome stands (project={ProjectId}, call={CallId})")]
    private partial void LogCreditAlreadySettled(Guid projectId, Guid callId);

    /// <summary>The structured record of a payload withheld because masking left a secret-shaped value (counts only, never values).</summary>
    /// <param name="projectId">The project whose call was not sent.</param>
    /// <param name="findings">How many rule findings the report holds.</param>
    [LoggerMessage(
        EventId = 8612,
        Level = LogLevel.Warning,
        Message = "Healing LLM payload withheld after redaction left a residual (project={ProjectId}, findings={Findings})")]
    private partial void LogLeakBlocked(Guid projectId, int findings);

    /// <summary>The structured record of an answer the provider did not finish as asked (no content).</summary>
    /// <param name="callId">The call that was answered.</param>
    /// <param name="stopReason">The provider's own stop reason.</param>
    [LoggerMessage(
        EventId = 8615,
        Level = LogLevel.Warning,
        Message = "Healing LLM answer ended early (call={CallId}, stopReason={StopReason})")]
    private partial void LogStoppedEarly(Guid callId, string stopReason);

    /// <summary>The structured record of an account alert the sink did not take.</summary>
    /// <param name="exceptionType">The sink's failure.</param>
    [LoggerMessage(
        EventId = 8616,
        Level = LogLevel.Error,
        Message = "The AI provider account alert sink failed ({ExceptionType}); the next refused call raises it again")]
    private partial void LogAccountAlertFailed(string exceptionType);

    // A call that went through proves the account works again, so the next refusal of it alerts anew.
    private void Observe(HealingLlmResult result, Guid callId)
    {
        if (!result.ProviderAccount && (result.Usage is not null || result.Status == HealingLlmStatuses.Ok))
        {
            accountLatch.Clear();
        }

        if (result.StopReason is { } reason && !string.Equals(reason, "end_turn", StringComparison.Ordinal))
        {
            LogStoppedEarly(callId, reason);
        }
    }

    private async Task AlertProviderAccountAsync()
    {
        if (!accountLatch.TryRaise())
        {
            return;
        }

        try
        {
            await alerts.NotifyAsync(new ProviderAccountAlert(clock.GetUtcNow()), CancellationToken.None)
                .AsTask()
                .WaitAsync(AlertTimeout, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            accountLatch.Clear();
            LogAccountAlertFailed(exception.GetType().Name);
        }
    }
}
