using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.Modules.Usage.Application.Plans;
using Evidgate.Modules.Usage.Domain;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Usage.Infrastructure.Persistence;

/// <summary>What the publish function answered.</summary>
internal sealed record PlanPublishAnswer(string Outcome, Guid? RevisionId, long? Seq, DateTimeOffset? CreatedAt);

/// <summary>What the assignment function answered; a <c>stale</c> answer carries the current assignment's id.</summary>
internal sealed record PlanAssignAnswer(string Outcome, Guid? AssignmentId, PlanAssignmentReceipt? Receipt);

/// <summary>What the assignment read answered; <see cref="View"/> is null unless it was admitted.</summary>
internal sealed record PlanViewAnswer(string Outcome, PlanAssignmentView? View, Guid? GrantId);

/// <summary>One assignment to write.</summary>
internal sealed record PlanAssignCommand(
    Guid OrgId,
    Guid ExpectedAssignment,
    Guid AssignmentId,
    Guid PlanRevisionId,
    string RequestKey,
    byte[] RequestHash,
    string? RequestId,
    string? TraceId);

/// <summary>
/// The plan functions, run on the staff-session login. Each derives the operator from the presented session hashes
/// and decides the sign-in age, the grant and the precondition itself.
/// </summary>
internal static class UsagePlanStore
{
    internal static async Task<PlanPublishAnswer> PublishAsync(
        NpgsqlDataSource dataSource,
        byte[][] hashes,
        string code,
        Guid expected,
        PlanTerms terms,
        string? requestId,
        CancellationToken cancellationToken)
    {
        await using var command = Command(
            dataSource,
            "select outcome, revision_id, seq, created_at from evidgate.usage_plan_publish("
            + "@hashes, @code, @expected, @id, @label, @results, @ai, @request_id)",
            hashes);
        command.Parameters.AddWithValue("code", code);
        command.Parameters.AddWithValue("expected", expected);
        command.Parameters.AddWithValue("id", Guid.CreateVersion7());
        command.Parameters.AddWithValue("label", terms.Label);
        command.Parameters.AddWithValue("results", terms.Results);
        command.Parameters.AddWithValue("ai", terms.AiCreditMicro);
        command.Parameters.Add(Text("request_id", requestId));

        try
        {
            await using var reader = await SingleAsync(command, cancellationToken).ConfigureAwait(false);
            return new PlanPublishAnswer(
                reader.GetString(0),
                await NullableAsync<Guid>(reader, 1, cancellationToken).ConfigureAwait(false),
                await NullableAsync<long>(reader, 2, cancellationToken).ConfigureAwait(false),
                await NullableAsync<DateTimeOffset>(reader, 3, cancellationToken).ConfigureAwait(false));
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new AuditBusyException(exception);
        }
    }

    /// <summary>The newest revision of each plan after <paramref name="afterCode"/>, in code order.</summary>
    internal static async Task<IReadOnlyList<PlanRevisionView>> ListAsync(
        NpgsqlDataSource dataSource, byte[][] hashes, string? afterCode, int limit, CancellationToken cancellationToken)
    {
        await using var command = Command(
            dataSource, "select * from evidgate.usage_plan_list(@hashes, @after, @limit)", hashes);
        command.Parameters.Add(Text("after", afterCode));
        command.Parameters.AddWithValue("limit", limit);
        return await RevisionsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One plan's revisions older than <paramref name="beforeSeq"/>, newest first.</summary>
    internal static async Task<IReadOnlyList<PlanRevisionView>> HistoryAsync(
        NpgsqlDataSource dataSource,
        byte[][] hashes,
        string code,
        long? beforeSeq,
        int limit,
        CancellationToken cancellationToken)
    {
        await using var command = Command(
            dataSource, "select * from evidgate.usage_plan_history(@hashes, @code, @before, @limit)", hashes);
        command.Parameters.AddWithValue("code", code);
        command.Parameters.Add(new NpgsqlParameter<long?>("before", beforeSeq));
        command.Parameters.AddWithValue("limit", limit);
        return await RevisionsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<PlanAssignAnswer> AssignAsync(
        NpgsqlDataSource dataSource,
        byte[][] hashes,
        PlanAssignCommand assignment,
        CancellationToken cancellationToken)
    {
        await using var command = Command(
            dataSource,
            "select outcome, assignment_id, plan_revision_id, results_limit, ai_credit_limit_micro, effective_at, "
            + "grant_id, previous_plan_revision_id from evidgate.usage_plan_assign("
            + "@hashes, @org_id, @expected, @id, @revision, @key, @request_hash, @request_id, @trace_id)",
            hashes);
        command.Parameters.AddWithValue("org_id", assignment.OrgId);
        command.Parameters.AddWithValue("expected", assignment.ExpectedAssignment);
        command.Parameters.AddWithValue("id", assignment.AssignmentId);
        command.Parameters.AddWithValue("revision", assignment.PlanRevisionId);
        command.Parameters.AddWithValue("key", assignment.RequestKey);
        command.Parameters.AddWithValue("request_hash", assignment.RequestHash);
        command.Parameters.Add(Text("request_id", assignment.RequestId));
        command.Parameters.Add(Text("trace_id", assignment.TraceId));

        try
        {
            await using var reader = await SingleAsync(command, cancellationToken).ConfigureAwait(false);
            var outcome = reader.GetString(0);
            var id = await NullableAsync<Guid>(reader, 1, cancellationToken).ConfigureAwait(false);
            var receipt = outcome is "assigned" or "replayed"
                ? new PlanAssignmentReceipt(
                    id!.Value,
                    reader.GetGuid(2),
                    PlanLimitView.Of(reader.GetInt64(3), reader.GetInt64(4)),
                    await reader.GetFieldValueAsync<DateTimeOffset>(5, cancellationToken).ConfigureAwait(false),
                    reader.GetGuid(6),
                    await NullableAsync<Guid>(reader, 7, cancellationToken).ConfigureAwait(false))
                : null;
            return new PlanAssignAnswer(outcome, id, receipt);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new AuditBusyException(exception);
        }
    }

    internal static async Task<PlanViewAnswer> ViewAsync(
        NpgsqlDataSource dataSource,
        byte[][] hashes,
        Guid orgId,
        string? requestId,
        string? traceId,
        CancellationToken cancellationToken)
    {
        await using var command = Command(
            dataSource,
            "select outcome, assignment_id, plan_revision_id, plan_code, plan_seq, label, results_limit, "
            + "ai_credit_limit_micro, effective_at, period, results_used, results_cap, ai_credit_spent_micro, "
            + "ai_credit_cap_micro, grant_id from evidgate.usage_plan_assignment_view("
            + "@hashes, @org_id, @request_id, @trace_id)",
            hashes);
        command.Parameters.AddWithValue("org_id", orgId);
        command.Parameters.Add(Text("request_id", requestId));
        command.Parameters.Add(Text("trace_id", traceId));

        try
        {
            await using var reader = await SingleAsync(command, cancellationToken).ConfigureAwait(false);
            var outcome = reader.GetString(0);
            if (outcome is not ("assigned" or "unassigned"))
            {
                return new PlanViewAnswer(outcome, null, null);
            }

            var resultsLimit = await NullableAsync<long>(reader, 6, cancellationToken).ConfigureAwait(false);
            var aiLimit = await NullableAsync<long>(reader, 7, cancellationToken).ConfigureAwait(false);
            var view = new PlanAssignmentView(
                outcome,
                await NullableAsync<Guid>(reader, 1, cancellationToken).ConfigureAwait(false),
                await NullableAsync<Guid>(reader, 2, cancellationToken).ConfigureAwait(false),
                await TextOrNullAsync(reader, 3, cancellationToken).ConfigureAwait(false),
                await NullableAsync<long>(reader, 4, cancellationToken).ConfigureAwait(false),
                await TextOrNullAsync(reader, 5, cancellationToken).ConfigureAwait(false),
                await NullableAsync<DateTimeOffset>(reader, 8, cancellationToken).ConfigureAwait(false),
                reader.GetString(9),
                [
                    new(PlanMetrics.Results, PlanMetrics.ResultsUnit, resultsLimit,
                        await NullableAsync<decimal>(reader, 11, cancellationToken).ConfigureAwait(false),
                        reader.GetDecimal(10)),
                    new(PlanMetrics.AiCredit, PlanMetrics.AiCreditUnit, aiLimit,
                        await NullableAsync<long>(reader, 13, cancellationToken).ConfigureAwait(false),
                        reader.GetInt64(12)),
                ]);
            return new PlanViewAnswer(outcome, view, reader.GetGuid(14));
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new AuditBusyException(exception);
        }
    }

    private static NpgsqlCommand Command(NpgsqlDataSource dataSource, string sql, byte[][] hashes)
    {
        var command = dataSource.CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        return command;
    }

    private static NpgsqlParameter Text(string name, string? value) =>
        new(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };

    private static async Task<NpgsqlDataReader> SingleAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return reader;
        }

        await reader.DisposeAsync().ConfigureAwait(false);
        throw new InvalidOperationException("a plan function answered no row");
    }

    private static async Task<T?> NullableAsync<T>(
        NpgsqlDataReader reader, int column, CancellationToken cancellationToken)
        where T : struct =>
        await reader.IsDBNullAsync(column, cancellationToken).ConfigureAwait(false)
            ? null
            : await reader.GetFieldValueAsync<T>(column, cancellationToken).ConfigureAwait(false);

    private static async Task<string?> TextOrNullAsync(
        NpgsqlDataReader reader, int column, CancellationToken cancellationToken) =>
        await reader.IsDBNullAsync(column, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(column);

    private static async Task<IReadOnlyList<PlanRevisionView>> RevisionsAsync(
        NpgsqlCommand command, CancellationToken cancellationToken)
    {
        var rows = new List<PlanRevisionView>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new PlanRevisionView(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetInt64(2),
                reader.GetString(3),
                PlanLimitView.Of(reader.GetInt64(4), reader.GetInt64(5)),
                reader.GetGuid(6),
                await reader.GetFieldValueAsync<DateTimeOffset>(7, cancellationToken).ConfigureAwait(false)));
        }

        return rows;
    }
}
