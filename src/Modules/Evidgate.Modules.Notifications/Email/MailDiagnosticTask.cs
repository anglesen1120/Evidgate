using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Delivery;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Notifications.Email;

/// <summary>Payload of one diagnostic send: only the row it drives, never an address.</summary>
internal sealed record MailDiagnosticPayload(Guid DiagnosticId);

/// <summary>
/// Sends the operator's test message through the live sender under the revision the row names. The recipient comes
/// from the deployment at dispatch and is never stored, logged or answered; a redelivery re-sends the same
/// idempotency key and finds the row already ended. A test is sent once: an unanswered or retryable provider
/// result reads as failed, so staff see the first answer and ask again.
/// </summary>
internal sealed partial class MailDiagnosticTaskHandler(
    NpgsqlDataSource dataSource,
    EmailSuppressions suppressions,
    IServiceScopeFactory serviceScopes,
    ILogger<MailDiagnosticTaskHandler> logger) : ITaskHandler<MailDiagnosticPayload>
{
    internal const string Type = "mail.diagnostic.send";

    internal const string AcceptedState = "provider_accepted";

    internal const string FailedState = "failed";

    internal const string SuppressedState = "suppressed";

    internal const string SuppressedCode = "address_suppressed";

    private const string Subject = "Evidgate mail test / Kiểm tra gửi thư Evidgate";

    private const string Body =
        "This is a test message from the Evidgate operator console. No action is needed.\n"
        + "Đây là thư thử nghiệm từ bảng điều khiển vận hành Evidgate. Bạn không cần làm gì.";

    private const string Html = "<p>This is a test message from the Evidgate operator console. No action is needed.</p>"
        + "<p>Đây là thư thử nghiệm từ bảng điều khiển vận hành Evidgate. Bạn không cần làm gì.</p>";

    private const string ReadSql = "select revision_id, state from evidgate.mail_diagnostic_read(@id)";

    private const string FinishSql = "select evidgate.mail_diagnostic_finish(@id, @state, @code)";

    /// <inheritdoc />
    public string TaskType => Type;

    /// <inheritdoc />
    public bool RequiresTenant => false;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        MailDiagnosticPayload payload, ITenantScope? scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var row = await ReadAsync(payload.DiagnosticId, cancellationToken).ConfigureAwait(false);
        if (row is not { State: "queued" } queued)
        {
            return;
        }

        var (state, code) = await AttemptAsync(payload.DiagnosticId, queued.RevisionId, cancellationToken)
            .ConfigureAwait(false);
        await FinishAsync(payload.DiagnosticId, state, code, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(string State, string? Code)> AttemptAsync(
        Guid diagnosticId, Guid revisionId, CancellationToken cancellationToken)
    {
        await using var attempt = serviceScopes.CreateAsyncScope();
        var options = attempt.ServiceProvider.GetRequiredService<IOptions<NotificationOptions>>().Value;
        var recipient = options.DiagnosticRecipient?.Trim();

        if (!options.EmailEnabled)
        {
            return (FailedState, "mail_disabled");
        }

        if (string.IsNullOrEmpty(recipient) || !NotificationValidation.IsValidBareAddress(recipient))
        {
            return (FailedState, "diagnostic_recipient_missing");
        }

        if (!suppressions.CanHash)
        {
            return (FailedState, "suppression_unavailable");
        }

        if (await suppressions.IsSuppressedAsync(recipient, cancellationToken).ConfigureAwait(false))
        {
            return (SuppressedState, SuppressedCode);
        }

        var sender = attempt.ServiceProvider.GetRequiredService<IEmailSender>();
        return await SendAsync(sender, recipient, diagnosticId, revisionId, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(string State, string? Code)> SendAsync(
        IEmailSender sender, string recipient, Guid diagnosticId, Guid revisionId, CancellationToken cancellationToken)
    {
        EmailSendResult result;
        try
        {
            result = await sender.SendAsync(
                    new EmailMessage
                    {
                        Recipient = recipient,
                        Subject = Subject,
                        Text = Body,
                        Html = Html,
                        ConfigurationRevision = revisionId,
                    },
                    "mail.diagnostic:" + diagnosticId.ToString("D"),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The sender's message can repeat what it was sent; only the fixed code is kept.
            result = new EmailSendResult(EmailSendOutcome.Permanent, ErrorCode: "send_error");
        }

        return result.Outcome == EmailSendOutcome.Sent
            ? (AcceptedState, null)
            : (FailedState, NotificationValidation.NormalizeCode(
                result.ErrorCode, result.Outcome == EmailSendOutcome.Retryable ? "provider_unavailable" : "provider_refused"));
    }

    private async Task<(Guid RevisionId, string State)?> ReadAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(ReadSql);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? (reader.GetGuid(0), reader.GetString(1))
            : null;
    }

    private async Task FinishAsync(Guid id, string state, string? code, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(FinishSql);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });
        command.Parameters.Add(new NpgsqlParameter("state", NpgsqlDbType.Text) { Value = state });
        command.Parameters.Add(new NpgsqlParameter("code", NpgsqlDbType.Text) { Value = (object?)code ?? DBNull.Value });
        var ended = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
        if (ended)
        {
            LogFinished(logger, id, state, code ?? "none");
        }
    }

    [LoggerMessage(EventId = 8640, Level = LogLevel.Information,
        Message = "mail diagnostic {DiagnosticId} ended {State} ({FailureCode})")]
    private static partial void LogFinished(ILogger logger, Guid diagnosticId, string state, string failureCode);
}

/// <summary>Registers the diagnostic send task in the Worker and the Api (the latter for tests and composition).</summary>
internal static class MailDiagnosticRegistration
{
    internal static IServiceCollection AddMailDiagnostic(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddTaskHandler<MailDiagnosticPayload, MailDiagnosticTaskHandler>();
        return services;
    }
}
