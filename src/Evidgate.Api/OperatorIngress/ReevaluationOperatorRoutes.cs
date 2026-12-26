using System.Text.Json;
using Evidgate.Api.Endpoints;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Evaluation;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Api.OperatorIngress;

/// <summary>
/// The operator command that asks for a new evaluation of one run's frozen evidence. The database derives the
/// operator from the live session, checks the sign-in age and the run, and writes the evaluation task and the
/// organization's audit row in one transaction. Excluded from the served OpenAPI document.
/// </summary>
internal static class ReevaluationOperatorRoutes
{
    private const string RunParameter = "r";

    private const string RevisionMember = "evidence_revision";

    private static readonly Error SignInRequired = Error.Denied(
        "sign_in_required",
        "asking for a re-evaluation needs a sign-in from the last fifteen minutes; sign in again");

    /// <summary>Maps the re-evaluation route on the operator ingress.</summary>
    internal static void MapReevaluationOperatorEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var writes = app.MapGroup("/internal/operator")
            .ExcludeFromDescription()
            .RequireOperatorStaffCommand()
            .AddEndpointFilter<ResultEndpointFilter>();
        writes.MapPost(
                $"/orgs/{{{SupportOperatorRoutes.OrgParameter}:guid}}/runs/{{{RunParameter}:guid}}/evaluations",
                RequestAsync)
            .WithMetadata(new RequestBodyLimitMetadata(OperatorRequests.MaxBodyBytes, SchemaKey: null, HandlerOwned: false));
    }

    private static async Task<Result<ReevaluationAccepted>> RequestAsync(
        Guid o,
        Guid r,
        HttpContext context,
        OperatorSessions sessions,
        OperatorSessionStore staff,
        IOptions<TasksOptions> tasks)
    {
        if (await OperatorRequests.BodyAsync(context).ConfigureAwait(false) is not { } body
            || !TryReadRevision(body, out var revision))
        {
            return Result.Failure<ReevaluationAccepted>(OperatorRequests.InvalidBody(
                "the request body must be a JSON object, empty or with an integer \"evidence_revision\""));
        }

        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<ReevaluationAccepted>(SupportGrantRequests.Unauthenticated);
        }

        await using var command = staff.DataSource.CreateCommand(
            "select outcome, task_id, revision_no from evidgate.run_reevaluation_request("
            + "@hashes, @org_id, @run_id, @revision, @queue, @evaluator_version, @request_id, @trace_id)");
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        command.Parameters.AddWithValue("org_id", o);
        command.Parameters.AddWithValue("run_id", r);
        command.Parameters.Add(new NpgsqlParameter("revision", NpgsqlDbType.Integer)
        {
            Value = (object?)revision ?? DBNull.Value,
        });
        command.Parameters.AddWithValue(
            "queue", TaskQueueRouting.QueueFor(tasks.Value, EvidenceRevisionFrozenContract.OutboxTaskType));
        command.Parameters.AddWithValue("evaluator_version", IPolicyEvaluator.EvaluatorVersion);
        command.Parameters.Add(new NpgsqlParameter<string?>("request_id", SupportRequestIds.RequestId));
        command.Parameters.Add(new NpgsqlParameter<string?>("trace_id", SupportRequestIds.TraceId));

        try
        {
            return await AnswerAsync(command, context.RequestAborted).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            // Another writer holds the organization's audit chain; nothing was asked and the command can be sent again.
            throw new AuditBusyException(exception);
        }
    }

    private static async Task<Result<ReevaluationAccepted>> AnswerAsync(
        NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("run_reevaluation_request answered no row");
        }

        return reader.GetString(0) switch
        {
            "queued" => Result.Success(
                new ReevaluationAccepted(reader.GetGuid(1), reader.GetInt32(2)), StatusCodes.Status202Accepted),
            "unauthenticated" => Result.Failure<ReevaluationAccepted>(SupportGrantRequests.Unauthenticated),
            "sign_in_required" => Result.Failure<ReevaluationAccepted>(SignInRequired),
            "not_found" => Result.Failure<ReevaluationAccepted>(Error.NotFound("no such run")),
            "run_canceled" => Result.Failure<ReevaluationAccepted>(
                Error.Conflict("run_canceled", "a canceled run is not evaluated again")),
            "no_frozen_revision" => Result.Failure<ReevaluationAccepted>(
                Error.Conflict("no_frozen_revision", "the run has no frozen evidence revision yet")),
            "revision_unknown" => Result.Failure<ReevaluationAccepted>(
                Error.Unprocessable("revision_unknown", "the run has no frozen evidence revision with that number")),
            "evaluator_changed" => Result.Failure<ReevaluationAccepted>(Error.Conflict(
                "evaluator_changed", "the revision holds the verdict of another evaluator version, which stays")),
            var other => throw new InvalidOperationException($"run_reevaluation_request answered '{other}'"),
        };
    }

    // An empty object asks for the newest revision; a number no revision carries is the database's to refuse.
    private static bool TryReadRevision(JsonElement body, out int? revision)
    {
        revision = null;
        if (body.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (body.GetPropertyCount() == 0)
        {
            return true;
        }

        if (body.GetPropertyCount() != 1
            || !body.TryGetProperty(RevisionMember, out var property)
            || property.ValueKind != JsonValueKind.Number
            || !property.TryGetInt32(out var number))
        {
            return false;
        }

        revision = number;
        return true;
    }
}

/// <summary>The evaluation task one accepted ask wrote, and the frozen revision it names.</summary>
internal sealed record ReevaluationAccepted(Guid TaskId, int EvidenceRevision);
