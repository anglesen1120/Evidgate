using System.Globalization;
using Evidgate.Api.Endpoints;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.Operators.Settings;
using Evidgate.Modules.Notifications;
using Evidgate.Modules.Notifications.Email;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Api.OperatorIngress;

/// <summary>
/// The operator's mail test: ask for one message through the live sender under the mail settings revision the
/// caller read, and read back what became of it. Platform scope, excluded from the served document.
/// </summary>
internal static class MailDiagnosticOperatorRoutes
{
    private const string Prefix = "/internal/operator/mail";

    private const string IdParameter = "id";

    /// <summary>Maps the mail diagnostic routes on the operator ingress.</summary>
    internal static void MapMailDiagnosticOperatorEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var reads = app.MapGroup(Prefix)
            .ExcludeFromDescription()
            .RequireOperatorAccess(OperatorAccess.Session)
            .AddEndpointFilter<ResultEndpointFilter>();
        reads.MapGet($"/diagnostics/{{{IdParameter}:guid}}", GetAsync);

        var commands = app.MapGroup(Prefix)
            .ExcludeFromDescription()
            .RequireOperatorStaffCommand()
            .AddEndpointFilter<ResultEndpointFilter>();
        commands.MapPost("/diagnostics", RequestAsync)
            .WithoutRequestBody()
            .WithMetadata(new RequestBodyLimitMetadata(OperatorRequests.MaxBodyBytes, SchemaKey: null, HandlerOwned: false));
    }

    private static async Task<Result<MailDiagnosticView>> GetAsync(
        Guid id,
        HttpContext context,
        OperatorSessions sessions,
        OperatorSessionStore staff,
        CancellationToken cancellationToken)
    {
        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<MailDiagnosticView>(PlatformSettingsAdministration.Unauthenticated);
        }

        await using var command = staff.DataSource.CreateCommand(
            "select diagnostic_id, revision_id, state, failure_code, created_at, finished_at "
            + "from evidgate.mail_diagnostic_view(@hashes, @id)");
        command.Parameters.Add(Hashes(hashes));
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result.Failure<MailDiagnosticView>(Error.NotFound("no such mail diagnostic"));
        }

        return Result.Success(new MailDiagnosticView(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetString(2),
            await reader.IsDBNullAsync(3, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(3),
            await reader.GetFieldValueAsync<DateTimeOffset>(4, cancellationToken).ConfigureAwait(false),
            await reader.IsDBNullAsync(5, cancellationToken).ConfigureAwait(false)
                ? null
                : await reader.GetFieldValueAsync<DateTimeOffset>(5, cancellationToken).ConfigureAwait(false)));
    }

    private static async Task<Result<MailDiagnosticAccepted>> RequestAsync(
        HttpContext context,
        OperatorSessions sessions,
        OperatorSessionStore staff,
        IOptions<TasksOptions> tasks,
        IOptions<NotificationOptions> notifications,
        CancellationToken cancellationToken)
    {
        if (PlatformSettingsOperatorRoutes.ExpectedRevision(context, out var expected) is { } precondition)
        {
            return Result.Failure<MailDiagnosticAccepted>(precondition);
        }

        if (context.Request.HasJsonContentType() && await OperatorRequests.BodyAsync(context).ConfigureAwait(false) is not null)
        {
            return Result.Failure<MailDiagnosticAccepted>(
                OperatorRequests.InvalidBody("the request takes no body fields"));
        }

        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<MailDiagnosticAccepted>(PlatformSettingsAdministration.Unauthenticated);
        }

        if (string.IsNullOrWhiteSpace(notifications.Value.DiagnosticRecipient))
        {
            return Result.Failure<MailDiagnosticAccepted>(
                Error.Conflict("diagnostic_recipient_missing", "no test recipient is configured for this deployment"));
        }

        if (!notifications.Value.EmailEnabled)
        {
            return Result.Failure<MailDiagnosticAccepted>(
                Error.Conflict("mail_disabled", "outbound mail is off in this deployment"));
        }

        return await EnqueueAsync(context, staff, tasks.Value, hashes, expected, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<MailDiagnosticAccepted>> EnqueueAsync(
        HttpContext context,
        OperatorSessionStore staff,
        TasksOptions tasks,
        byte[][] hashes,
        Guid expected,
        CancellationToken cancellationToken)
    {
        await using var command = staff.DataSource.CreateCommand(
            "select outcome, diagnostic_id, revision_id, retry_after_seconds "
            + "from evidgate.mail_diagnostic_request(@hashes, @expected, @queue, @request_id)");
        command.Parameters.Add(Hashes(hashes));
        command.Parameters.Add(new NpgsqlParameter("expected", NpgsqlDbType.Uuid) { Value = expected });
        command.Parameters.Add(new NpgsqlParameter("queue", NpgsqlDbType.Text)
        {
            Value = TaskQueueRouting.QueueFor(tasks, MailDiagnosticTaskHandler.Type),
        });
        command.Parameters.Add(new NpgsqlParameter("request_id", NpgsqlDbType.Text)
        {
            Value = (object?)SupportRequestIds.RequestId ?? DBNull.Value,
        });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("mail_diagnostic_request answered no row");
        }

        var outcome = reader.GetString(0);
        return outcome switch
        {
            "queued" => Result.Success(
                new MailDiagnosticAccepted(
                    await reader.GetFieldValueAsync<Guid>(1, cancellationToken).ConfigureAwait(false),
                    "queued",
                    await reader.GetFieldValueAsync<Guid>(2, cancellationToken).ConfigureAwait(false)),
                StatusCodes.Status202Accepted),
            "stale" => Result.Failure<MailDiagnosticAccepted>(
                Stale(context, await reader.IsDBNullAsync(2, cancellationToken).ConfigureAwait(false)
                    ? null
                    : await reader.GetFieldValueAsync<Guid>(2, cancellationToken).ConfigureAwait(false))),
            "sign_in_required" => Result.Failure<MailDiagnosticAccepted>(
                PlatformSettingsAdministration.SignInRequired),
            "rate_limited" => Result.Failure<MailDiagnosticAccepted>(
                Limited(context, await reader.IsDBNullAsync(3, cancellationToken).ConfigureAwait(false)
                    ? 60
                    : await reader.GetFieldValueAsync<int>(3, cancellationToken).ConfigureAwait(false))),
            "unauthenticated" => Result.Failure<MailDiagnosticAccepted>(
                PlatformSettingsAdministration.Unauthenticated),
            _ => throw new InvalidOperationException($"mail_diagnostic_request answered '{outcome}'"),
        };
    }

    private static NpgsqlParameter Hashes(byte[][] hashes) =>
        new("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes };

    private static Error Stale(HttpContext context, Guid? current)
    {
        if (current is { } revision)
        {
            context.Response.Headers.ETag = $"\"{revision:D}\"";
        }

        return new Error(
            ApiErrorCode.PreconditionFailed,
            "the mail settings have a newer revision; read them again before testing",
            StatusCodes.Status412PreconditionFailed,
            Details: [new ErrorDetail(HeaderNames.IfMatch, "stale")]);
    }

    private static Error Limited(HttpContext context, int retryAfterSeconds)
    {
        context.Response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        return new Error(
            ApiErrorCode.RateLimited,
            "at most three mail tests per hour; try again later",
            StatusCodes.Status429TooManyRequests,
            Retryable: true);
    }
}

/// <summary>One accepted test send, as the command answers it.</summary>
internal sealed record MailDiagnosticAccepted(Guid Id, string State, Guid RevisionId);

/// <summary>What became of one test send. <c>provider_accepted</c> is never worded as delivered.</summary>
internal sealed record MailDiagnosticView(
    Guid Id, Guid RevisionId, string State, string? FailureCode, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt);
