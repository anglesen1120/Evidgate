using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Endpoints;
using Microsoft.AspNetCore.Http;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>The body of a support access request.</summary>
internal sealed record SupportGrantRequestBody(
    Guid? OrgId, string[]? Scopes, Guid[]? ProjectIds, string? Reason, DateTimeOffset? ExpiresAt);

/// <summary>A filed request, as the operator gets it back.</summary>
internal sealed record SupportGrantFiled(Guid Id, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <summary>
/// The operator's side of a support grant: file a request and read their own. Both run as the staff session
/// credential, and the database derives the operator from the live session, never from an argument.
/// </summary>
internal sealed class SupportGrantRequests(OperatorSessions sessions, OperatorSessionStore store)
{
    /// <summary>
    /// The scopes a request may name: the read permissions a shipped operator route uses, and <c>billing:write</c>,
    /// which opens only the plan assignment of the organization and no row-level read. <c>usage:read</c> reads the
    /// organization's totals, so a request for it alone names no project.
    /// </summary>
    internal static readonly IReadOnlySet<string> Scopes = new HashSet<string>(StringComparer.Ordinal)
    {
        Permissions.Project.Read,
        Permissions.Billing.Write,
        Permissions.Usage.Read,
    };

    private const int MaxProjects = 100;

    private const int MaxReasonCodePoints = 1000;

    /// <summary>The answer to a staff request without a live session.</summary>
    internal static readonly Error Unauthenticated = new(
        ApiErrorCode.Unauthenticated, "sign in to the operator console", StatusCodes.Status401Unauthorized);

    /// <summary>Files one request, or answers the one the same key already filed.</summary>
    internal async Task<Result<SupportGrantFiled>> FileAsync(
        HttpContext context, SupportGrantRequestBody body, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(body);

        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<SupportGrantFiled>(Unauthenticated);
        }

        if (EdgeInputs.IdempotencyKeyError(idempotencyKey) is { } badKey)
        {
            return Result.Failure<SupportGrantFiled>(badKey);
        }

        if (Validate(body, out var request) is { } refusal)
        {
            return Result.Failure<SupportGrantFiled>(refusal);
        }

        try
        {
            return await InsertAsync(hashes, request, idempotencyKey, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new AuditBusyException(exception);
        }
    }

    private async Task<Result<SupportGrantFiled>> InsertAsync(
        byte[][] hashes, FiledRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        await using var command = store.DataSource.CreateCommand(
            "select outcome, grant_id, created_at, expires_at from evidgate.support_grant_file("
            + "@hashes, @org_id, @scopes, @project_ids, @reason, @expires_at, @key, @request_hash, @request_id, @trace_id)");
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        command.Parameters.AddWithValue("org_id", request.OrgId);
        command.Parameters.AddWithValue("scopes", request.Scopes);
        command.Parameters.AddWithValue("project_ids", request.ProjectIds);
        command.Parameters.AddWithValue("reason", request.Reason);
        command.Parameters.AddWithValue("expires_at", request.ExpiresAt);
        command.Parameters.AddWithValue("key", idempotencyKey);
        command.Parameters.AddWithValue("request_hash", Hash(request));
        command.Parameters.Add(new NpgsqlParameter<string?>("request_id", SupportRequestIds.RequestId));
        command.Parameters.Add(new NpgsqlParameter<string?>("trace_id", SupportRequestIds.TraceId));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("support_grant_file answered no row");
        }

        return reader.GetString(0) switch
        {
            "filed" or "replayed" => Result.Success(
                new SupportGrantFiled(
                    reader.GetGuid(1),
                    await reader.GetFieldValueAsync<DateTimeOffset>(2, cancellationToken).ConfigureAwait(false),
                    await reader.GetFieldValueAsync<DateTimeOffset>(3, cancellationToken).ConfigureAwait(false)),
                StatusCodes.Status201Created),
            "unauthenticated" => Result.Failure<SupportGrantFiled>(Unauthenticated),
            "key_conflict" => Result.Failure<SupportGrantFiled>(Error.Conflict(
                ApiErrorCode.IdempotencyConflict, "the Idempotency-Key was used for a different request")),
            "window_past" => Result.Failure<SupportGrantFiled>(Error.Unprocessable(
                "grant_window_invalid", "expires_at must be in the future")),
            "window_too_long" => Result.Failure<SupportGrantFiled>(Error.Unprocessable(
                "grant_window_too_long", "a support grant lasts at most 72 hours")),
            "too_many_open" => Result.Failure<SupportGrantFiled>(Error.Conflict(
                "too_many_open_requests", "too many of your requests are still waiting for approval")),
            "target_unknown" => Result.Failure<SupportGrantFiled>(Error.NotFound("no such organization or project")),
            var other => throw new InvalidOperationException($"support_grant_file answered '{other}'"),
        };
    }

    /// <summary>The caller's own grants, newest first.</summary>
    internal async Task<Result<SupportGrantList>> ListMineAsync(
        HttpContext context, string? cursor, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<SupportGrantList>(Unauthenticated);
        }

        DateTimeOffset? beforeCreatedAt = null;
        Guid? beforeId = null;
        if (cursor is not null)
        {
            if (!KeysetCursor.TryDecode(cursor, out var at, out var id))
            {
                return Result.Failure<SupportGrantList>(Error.Invalid(
                    "the cursor is not a value this endpoint issued", [new ErrorDetail("cursor", "malformed")]));
            }

            beforeCreatedAt = at;
            beforeId = id;
        }

        await using var command = store.DataSource.CreateCommand(
            "select id, org_id, operator_user_id, scopes, project_ids, reason, state, approved_by, approved_at, "
            + "expires_at, revoked_at, created_at from evidgate.support_grant_mine(@hashes, @before_at, @before_id, @limit)");
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        command.Parameters.Add(new NpgsqlParameter<DateTimeOffset?>("before_at", beforeCreatedAt?.ToUniversalTime()));
        command.Parameters.Add(new NpgsqlParameter<Guid?>("before_id", beforeId));
        command.Parameters.AddWithValue("limit", limit + 1);

        var rows = new List<SupportGrant>(limit + 1);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(await ReadGrantAsync(reader, cancellationToken).ConfigureAwait(false));
        }

        if (rows.Count <= limit)
        {
            return Result.Success(new SupportGrantList(rows, null));
        }

        rows.RemoveAt(limit);
        return Result.Success(new SupportGrantList(rows, KeysetCursor.Encode(rows[^1].CreatedAt, rows[^1].Id)));
    }

    private static async Task<SupportGrant> ReadGrantAsync(NpgsqlDataReader reader, CancellationToken cancellationToken)
    {
        async Task<T> Value<T>(int column) =>
            await reader.GetFieldValueAsync<T>(column, cancellationToken).ConfigureAwait(false);

        async Task<T?> Optional<T>(int column)
            where T : struct =>
            await reader.IsDBNullAsync(column, cancellationToken).ConfigureAwait(false)
                ? null
                : await Value<T>(column).ConfigureAwait(false);

        return new SupportGrant(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetGuid(2),
            await Value<string[]>(3).ConfigureAwait(false),
            await Value<Guid[]>(4).ConfigureAwait(false),
            reader.GetString(5),
            reader.GetString(6),
            await Optional<Guid>(7).ConfigureAwait(false),
            await Optional<DateTimeOffset>(8).ConfigureAwait(false),
            await Value<DateTimeOffset>(9).ConfigureAwait(false),
            await Optional<DateTimeOffset>(10).ConfigureAwait(false),
            await Value<DateTimeOffset>(11).ConfigureAwait(false));
    }

    // Shape only: the database decides the window, the cap and whether the target exists.
    private static Error? Validate(SupportGrantRequestBody body, out FiledRequest request)
    {
        request = new FiledRequest(Guid.Empty, [], [], string.Empty, default);

        if (body.OrgId is not { } orgId || body.ExpiresAt is not { } expiresAt)
        {
            return Invalid("org_id and expires_at are required", body.OrgId is null ? "/org_id" : "/expires_at", "required");
        }

        var scopes = body.Scopes ?? [];
        if (scopes.Length == 0 || scopes.Any(scope => scope is null || !Scopes.Contains(scope)))
        {
            return Error.Unprocessable(
                "scope_not_allowed", $"scopes must be one or more of: {string.Join(", ", Scopes)}");
        }

        var projects = body.ProjectIds ?? [];
        var organizationOnly = scopes.All(scope => scope == Permissions.Usage.Read);
        if (organizationOnly ? projects.Length != 0 : projects.Length is 0 or > MaxProjects)
        {
            return Invalid(
                $"project_ids must list 1..{MaxProjects} projects, and none for {Permissions.Usage.Read} alone",
                "/project_ids",
                "out_of_range");
        }

        if (CheckReason(body.Reason, out var reason) is { } reasonRefusal)
        {
            return reasonRefusal;
        }

        request = new FiledRequest(
            orgId,
            [.. scopes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            [.. projects.Distinct().Order()],
            reason,
            expiresAt.ToUniversalTime());
        return null;
    }

    private static Error? CheckReason(string? raw, out string reason)
    {
        reason = raw?.Trim() ?? string.Empty;
        if (reason.Length == 0)
        {
            return Invalid("the reason is required", "/reason", "required");
        }

        // Line breaks and tabs are the only control characters a reason may hold; invisible ones would hide a token.
        if (!UnicodeCleanliness.IsClean(reason.Replace("\r", null).Replace("\n", null).Replace("\t", null)))
        {
            return Invalid("the reason holds a control, format or unpaired character", "/reason", "invalid_text");
        }

        if (reason.EnumerateRunes().Count() > MaxReasonCodePoints)
        {
            return Invalid($"the reason must be at most {MaxReasonCodePoints} characters", "/reason", "too_long");
        }

        return SecretShape.ReasonLooksSecret(reason)
            ? Error.Unprocessable("secret_value_detected", "the reason looks like a credential; remove it and send the request again")
            : null;
    }

    private static Error Invalid(string message, string pointer, string code) =>
        Error.Invalid(message, [new ErrorDetail(pointer, code)]);

    private static byte[] Hash(FiledRequest request) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request)));

    private sealed record FiledRequest(
        Guid OrgId, string[] Scopes, Guid[] ProjectIds, string Reason, DateTimeOffset ExpiresAt);
}
