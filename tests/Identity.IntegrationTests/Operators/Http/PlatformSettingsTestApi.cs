using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Testing;
using Npgsql;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>A signed-in operator and the operator-origin client of its host.</summary>
internal sealed record SettingsActor(
    OperatorHttpTestHost Host, HttpClient Client, SignedInOperator Signed, string Subject);

/// <summary>One operator answer: status, raw body (for leak scans), ETag, error code and parsed JSON.</summary>
internal sealed record SettingsAnswer(
    HttpStatusCode Status, string Body, string? ETag, string? ErrorCode, JsonElement Json)
{
    internal bool IsSuccess => (int)Status is >= 200 and < 300;

    internal Guid RevisionId => Json.GetProperty("revision").GetProperty("id").GetGuid();

    internal long Sequence => Json.GetProperty("revision").GetProperty("seq").GetInt64();

    internal JsonElement Fields => Json.GetProperty("fields");
}

/// <summary>HTTP helpers of the platform-settings routes on a real operator host.</summary>
internal static class SettingsApi
{
    private static readonly string[] RunRead = ["run:read"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static string ViewPath(string group = PlatformSettingsGroups.Default) =>
        "/internal/operator/settings/" + group;

    internal static string HistoryPath(
        string group = PlatformSettingsGroups.Default, string? cursor = null, int? limit = null)
    {
        var query = new List<string>();
        if (cursor is not null)
        {
            query.Add("cursor=" + Uri.EscapeDataString(cursor));
        }

        if (limit is not null)
        {
            query.Add("limit=" + limit.Value.ToString(CultureInfo.InvariantCulture));
        }

        return ViewPath(group) + "/revisions" + (query.Count == 0 ? string.Empty : "?" + string.Join('&', query));
    }

    internal static string FieldsJson(int limit, string mode = PlatformSettingsGroups.DefaultMode) =>
        $$"""{"limit":{{limit}},"mode":{{JsonSerializer.Serialize(mode)}}}""";

    internal static string PublishJson(
        int limit, string mode = PlatformSettingsGroups.DefaultMode, IReadOnlyDictionary<string, string>? secrets = null) =>
        PublishJson(FieldsJson(limit, mode), secrets);

    internal static string PublishJson(string fieldsJson, IReadOnlyDictionary<string, string>? secrets = null)
    {
        var secretsJson = secrets is null
            ? string.Empty
            : ",\"secrets\":" + JsonSerializer.Serialize(secrets);
        return $$"""{"fields":{{fieldsJson}}{{secretsJson}}}""";
    }

    internal static string ApiTokenBody(DateTimeOffset expiresAt, string name = "settings-token") =>
        JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = name,
            ["permissions"] = RunRead,
            ["expires_at"] = expiresAt,
        });

    internal static Task<SettingsAnswer> ViewAsync(
        SettingsActor actor, string group = PlatformSettingsGroups.Default) =>
        SendOperatorAsync(actor, HttpMethod.Get, ViewPath(group));

    internal static Task<SettingsAnswer> HistoryAsync(
        SettingsActor actor,
        string group = PlatformSettingsGroups.Default,
        string? cursor = null,
        int? limit = null) =>
        SendOperatorAsync(actor, HttpMethod.Get, HistoryPath(group, cursor, limit));

    internal static Task<SettingsAnswer> PublishAsync(
        SettingsActor actor,
        string? ifMatch,
        string json,
        string group = PlatformSettingsGroups.Default) =>
        SendOperatorAsync(actor, HttpMethod.Put, ViewPath(group), json, ifMatch);

    internal static async Task<SettingsAnswer> SendOperatorAsync(
        SettingsActor actor,
        HttpMethod method,
        string path,
        string? json = null,
        string? ifMatch = null,
        bool proof = true,
        string? origin = OperatorHttpTestHost.Origin)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation(
            "Cookie",
            proof
                ? actor.Signed.CookieHeader
                : $"{OperatorSessions.CookieName}={actor.Signed.SessionCookie}");
        if (method != HttpMethod.Get && proof)
        {
            if (origin is not null)
            {
                request.Headers.TryAddWithoutValidation("Origin", origin);
            }

            request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", actor.Signed.XsrfToken);
        }

        AddContent(request, json, ifMatch);
        using var response = await actor.Client.SendAsync(request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        return ParseAnswer(response, body);
    }

    internal static async Task<SettingsAnswer> SendRawAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        Action<HttpRequestMessage> addHeaders,
        string? json = null,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        addHeaders(request);
        AddContent(request, json, ifMatch);
        using var response = await client.SendAsync(request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        return ParseAnswer(response, body);
    }

    internal static async Task<SettingsAnswer> CreateApiTokenAsync(
        HttpClient tenantClient,
        TenantSession admin,
        DateTimeOffset expiresAt,
        string name = "settings-token")
    {
        using var request = OperatorHttpTenantCredentials.Request(
            HttpMethod.Post,
            $"/v1/projects/{admin.ProjectId:D}/api-tokens",
            admin,
            ApiTokenBody(expiresAt, name),
            mutation: true);
        using var response = await tenantClient.SendAsync(request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        return ParseAnswer(response, body);
    }

    private static void AddContent(HttpRequestMessage request, string? json, string? ifMatch)
    {
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
    }

    private static SettingsAnswer ParseAnswer(HttpResponseMessage response, string body)
    {
        string? etag = response.Headers.TryGetValues("ETag", out var values) ? values.FirstOrDefault() : null;
        JsonElement json = default;
        string? errorCode = null;
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                json = document.RootElement.Clone();
                if (json.ValueKind == JsonValueKind.Object
                    && json.TryGetProperty("error", out var error)
                    && error.TryGetProperty("code", out var code))
                {
                    errorCode = code.GetString();
                }
            }
            catch (JsonException)
            {
                // A non-JSON failure page is still an answer; its status is what the caller asserts.
            }
        }

        return new SettingsAnswer(response.StatusCode, body, etag, errorCode, json);
    }
}

/// <summary>The durable rows of one settings group, as the test asserts "nothing changed".</summary>
internal sealed record SettingsState(
    long Revisions, Guid? CurrentRevision, long Notices, long Audits, string Secrets);

/// <summary>Database probes and the deadline polls of the platform-settings tests (they run as the admin role).</summary>
internal static class SettingsDb
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<SettingsState> StateAsync(
        DatabaseFixture database, string group = PlatformSettingsGroups.Default)
    {
        await using var connection = await OwnerConnectionAsync(database);
        var revisions = await ScalarAsync<long>(
            connection, "select count(*) from public.platform_setting_revision where group_name = @group", ("group", group));
        var current = await NullableGuidAsync(
            connection, "select revision_id from public.platform_setting_current where group_name = @group", ("group", group));
        var notices = await ScalarAsync<long>(
            connection, "select count(*) from public.platform_setting_notice where group_name = @group", ("group", group));
        var audits = await ScalarAsync<long>(
            connection, "select count(*) from public.platform_operator_audit where setting_group = @group", ("group", group));
        var secrets = await ScalarAsync<string>(
            connection,
            """
            select coalesce(string_agg(slot || ':' || id::text || ':' || state || ':' || (ciphertext is not null)::text,
                                      ',' order by id), '')
              from public.platform_secret_version
             where group_name = @group
            """,
            ("group", group));
        return new SettingsState(revisions, current, notices, audits, secrets);
    }

    internal static async Task<NpgsqlConnection> OwnerConnectionAsync(DatabaseFixture database)
    {
        var connection = new NpgsqlConnection(database.OwnerConnectionString);
        await connection.OpenAsync(Token);
        return connection;
    }

    internal static async Task<T> ScalarAsync<T>(
        DatabaseFixture database, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await OwnerConnectionAsync(database);
        return await ScalarAsync<T>(connection, sql, parameters);
    }

    internal static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(connection, sql, parameters);
        var result = await command.ExecuteScalarAsync(Token);
        return result is null or DBNull ? default! : (T)result;
    }

    internal static async Task<Guid?> CurrentRevisionAsync(
        DatabaseFixture database, string group = PlatformSettingsGroups.Default)
    {
        await using var connection = await OwnerConnectionAsync(database);
        return await NullableGuidAsync(
            connection, "select revision_id from public.platform_setting_current where group_name = @group", ("group", group));
    }

    internal static Task<string> SecretStateAsync(DatabaseFixture database, Guid versionId) =>
        ScalarAsync<string>(database, "select state from public.platform_secret_version where id = @id", ("id", versionId));

    internal static Task<long> SecretVersionCountAsync(
        DatabaseFixture database, string group = PlatformSettingsGroups.Default) =>
        ScalarAsync<long>(database, "select count(*) from public.platform_secret_version where group_name = @group", ("group", group));

    internal static Task<long> AuditCountAsync(DatabaseFixture database, string group, string? action = null) =>
        action is null
            ? ScalarAsync<long>(
                database, "select count(*) from public.platform_operator_audit where setting_group = @group", ("group", group))
            : ScalarAsync<long>(
                database,
                "select count(*) from public.platform_operator_audit where setting_group = @group and action = @action",
                ("group", group), ("action", action));

    internal static async Task<DateTimeOffset?> ApiTokenExpiryAsync(DatabaseFixture database, string prefix)
    {
        await using var connection = await OwnerConnectionAsync(database);
        await using var command = Command(
            connection, "select expires_at from public.api_token where prefix = @prefix", ("prefix", prefix));
        await using var reader = await command.ExecuteReaderAsync(Token);
        return await reader.ReadAsync(Token)
            ? await reader.GetFieldValueAsync<DateTimeOffset>(0, Token)
            : null;
    }

    internal static Task<long> ApiTokenCountAsync(DatabaseFixture database, Guid projectId) =>
        ScalarAsync<long>(database, "select count(*) from public.api_token where project_id = @project", ("project", projectId));

    internal static Task<long> CountAsync(DatabaseFixture database, string sql, params (string Name, object? Value)[] parameters) =>
        ScalarAsync<long>(database, sql, parameters);

    internal static async Task ExecuteAsync(
        DatabaseFixture database, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await OwnerConnectionAsync(database);
        await using var command = Command(connection, sql, parameters);
        await command.ExecuteNonQueryAsync(Token);
    }

    /// <summary>Polls until the probe is true or the deadline passes; the last answer wins.</summary>
    internal static async Task<bool> WaitUntilAsync(Func<Task<bool>> probe, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await probe())
            {
                return true;
            }

            await Task.Delay(25, Token);
        }

        return await probe();
    }

    internal static Task<bool> WaitUntilAsync(Func<bool> probe, TimeSpan timeout) =>
        WaitUntilAsync(() => Task.FromResult(probe()), timeout);

    private static NpgsqlCommand Command(
        NpgsqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private static async Task<Guid?> NullableGuidAsync(
        NpgsqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(connection, sql, parameters);
        var result = await command.ExecuteScalarAsync(Token);
        return result is Guid id ? id : null;
    }
}

/// <summary>A deterministic two-request barrier for the group check hook: both publishes reach the database together.</summary>
internal sealed class ArrivalBarrier(int parties)
{
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _arrived;

    internal async ValueTask WaitAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _arrived) == parties)
        {
            _reached.TrySetResult();
        }

        await _reached.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
    }

    internal Func<JsonElement, CancellationToken, ValueTask<bool>> CheckAsync() =>
        async (_, cancellationToken) =>
        {
            await WaitAsync(cancellationToken);
            return true;
        };
}
