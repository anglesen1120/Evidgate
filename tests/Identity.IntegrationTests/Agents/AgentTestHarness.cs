using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Shouldly;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// The shared helpers of the agent-identity acceptance tests: the fixed clock, a seeded pool and admin, raw
/// assertions built by hand (so a test can bend exactly one claim), the exchange call and the owner SQL that
/// arranges rows the routes cannot.
/// </summary>
internal static class AgentTestHarness
{
    /// <summary>The fixed instant every agent case starts at, close to real time so database clocks agree.</summary>
    internal static readonly DateTimeOffset FixedNow = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    /// <summary>One <c>X-Request-Id</c> every refusal sends, so two refusal bodies compare byte for byte.</summary>
    internal const string RefusalRequestId = "req-agent-refusal-fixed";

    internal const string AgentAudience = "urn:evidgate:agents:token";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>A fresh fixed clock at <see cref="FixedNow"/>.</summary>
    internal static FakeTimeProvider Clock() => new(FixedNow);

    /// <summary>The real host with agent authentication: CI key material, optional clock, optional log capture.</summary>
    internal static CiProducerJwtFactory Host(
        DatabaseFixture fixture,
        CiKeyMaterial keys,
        Guid org,
        Guid project,
        Guid adminUserId,
        TimeProvider? clock = null,
        ILoggerProvider? logs = null,
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? configureServices = null) =>
        CiProducerJwtFactory.Start(
            fixture, keys, org, project, adminUserId, "admin@example.test", clock, logs, settings, configureServices);

    /// <summary>Seeds an active <c>tenant_admin</c> and returns its user id and membership id.</summary>
    internal static async Task<(Guid UserId, Guid MembershipId)> SeedAdminAsync(
        DatabaseFixture fixture,
        Guid org,
        CancellationToken cancellationToken = default)
    {
        var userId = await IdentityTestData.SeedActiveMemberAsync(fixture, org, "tenant_admin", cancellationToken: cancellationToken);
        var membership = await ScalarAsync<Guid>(
            fixture,
            "select id from public.membership where org_id = @org and user_id = @user and status = 'active'",
            cancellationToken,
            ("org", org),
            ("user", userId));

        return (userId, membership);
    }

    /// <summary>Seeds one active agent pool as the owner, so a create has a pool to name.</summary>
    internal static async Task<Guid> SeedPoolAsync(
        DatabaseFixture fixture,
        Guid org,
        CancellationToken cancellationToken = default)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(
            fixture,
            "insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability) values (@id, @org, @key, 1, '{}'::jsonb)",
            cancellationToken,
            ("id", id),
            ("org", org),
            // The tail is random; a version 7 id starts with the millisecond, which two pools can share.
            ("key", "pool-" + id.ToString("N")[20..]));

        return id;
    }

    /// <summary>Inserts <paramref name="count"/> active identities of <paramref name="pool"/> directly, for the cap case.</summary>
    internal static Task SeedActiveIdentitiesAsync(
        DatabaseFixture fixture,
        Guid org,
        Guid pool,
        Guid createdBy,
        int count,
        CancellationToken cancellationToken = default) =>
        // The host clock is fixed, so seeded rows are dated from it and not from the database clock.
        ExecuteAsync(
            fixture,
            """
            insert into public.service_identity
                (id, org_id, pool_id, name, public_key, expires_at, created_by, created_at)
            select gen_random_uuid(), @org, @pool, 'bulk-' || i, @key, @now + interval '30 days', @created_by, @now
              from generate_series(1, @count) i
            """,
            cancellationToken,
            ("org", org),
            ("pool", pool),
            ("key", new byte[91]),
            ("created_by", createdBy),
            ("count", count),
            ("now", FixedNow));

    /// <summary>Inserts one identity row as the owner, for the revoked or expired cases.</summary>
    internal static async Task<Guid> SeedIdentityAsync(
        DatabaseFixture fixture,
        Guid org,
        Guid pool,
        Guid createdBy,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt,
        DateTimeOffset? revokedAt = null,
        CancellationToken cancellationToken = default)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(
            fixture,
            """
            insert into public.service_identity
                (id, org_id, pool_id, name, public_key, expires_at, revoked_at, created_by, created_at)
            values (@id, @org, @pool, 'seeded', @key, @expires_at, @revoked_at, @created_by, @created_at)
            """,
            cancellationToken,
            ("id", id),
            ("org", org),
            ("pool", pool),
            ("key", new byte[91]),
            ("expires_at", expiresAt),
            ("revoked_at", revokedAt is { } revoked ? revoked : DBNull.Value),
            ("created_by", createdBy),
            ("created_at", createdAt));

        return id;
    }

    /// <summary>Creates one identity through the member route and returns its body, bundle included.</summary>
    internal static async Task<ServiceIdentityCreatedResponse> CreateIdentityAsync(
        HttpClient client,
        Guid org,
        Guid pool,
        string name = "agent",
        DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            client,
            HttpMethod.Post,
            $"/v1/orgs/{org:D}/service-identities",
            new JsonObject
            {
                ["name"] = name,
                ["pool_id"] = pool.ToString("D"),
                ["expires_at"] = expiresAt?.ToString("O", CultureInfo.InvariantCulture),
            },
            cancellationToken: cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);

        return JsonSerializer.Deserialize<ServiceIdentityCreatedResponse>(body, Json)!;
    }

    /// <summary>Sends a request with the optional bearer token, JSON body and fixed request id.</summary>
    internal static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body = null,
        string? bearer = null,
        string? requestId = null,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(method, path);
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        if (requestId is not null)
        {
            request.Headers.Add("X-Request-Id", requestId);
        }

        if (body is string raw)
        {
            request.Content = new StringContent(raw, Encoding.UTF8, "application/json");
        }
        else if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Posts one assertion to the pre-tenant exchange route.</summary>
    internal static Task<HttpResponseMessage> ExchangeAsync(
        HttpClient client,
        string assertion,
        string? requestId = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            client,
            HttpMethod.Post,
            "/v1/agents/token",
            new JsonObject { ["assertion"] = assertion },
            requestId: requestId,
            cancellationToken: cancellationToken);

    /// <summary>Exchanges a valid assertion and returns the token response (asserting 200).</summary>
    internal static async Task<AgentTokenResponse> TokenAsync(
        HttpClient client,
        string assertion,
        CancellationToken cancellationToken = default)
    {
        using var response = await ExchangeAsync(client, assertion, cancellationToken: cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);

        return JsonSerializer.Deserialize<AgentTokenResponse>(body, Json)!;
    }

    /// <summary>The private key of a bundle, ready to sign an assertion; dispose it with the test.</summary>
    internal static ECDsa ImportKey(EnrolmentBundle bundle)
    {
        var key = ECDsa.Create();
        key.ImportFromPem(bundle.PrivateKey);

        return key;
    }

    /// <summary>Header and claims of a well-formed assertion for <paramref name="identityId"/> at <paramref name="issuedAt"/>.</summary>
    internal static Dictionary<string, object?> Claims(Guid identityId, DateTimeOffset issuedAt, string? jti = null) =>
        new(StringComparer.Ordinal)
        {
            ["iss"] = identityId.ToString("D"),
            ["sub"] = identityId.ToString("D"),
            ["aud"] = AgentAudience,
            ["jti"] = jti ?? Guid.CreateVersion7().ToString("D"),
            ["iat"] = issuedAt.ToUnixTimeSeconds(),
            ["exp"] = issuedAt.ToUnixTimeSeconds() + 60,
        };

    /// <summary>A well-formed assertion header.</summary>
    internal static Dictionary<string, object?> Es256 => new(StringComparer.Ordinal) { ["alg"] = "ES256", ["typ"] = "JWT" };

    /// <summary>A compact JWT from exact header and claims; <paramref name="sign"/> gets the signing input.</summary>
    internal static string RawJwt(
        IReadOnlyDictionary<string, object?> header,
        IReadOnlyDictionary<string, object?> payload,
        Func<byte[], byte[]>? sign = null)
    {
        var input = Base64Url(JsonSerializer.SerializeToUtf8Bytes(header))
            + "." + Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload));

        return input + "." + (sign is null ? string.Empty : Base64Url(sign(Encoding.ASCII.GetBytes(input))));
    }

    /// <summary>An ES256 assertion for <paramref name="identityId"/> signed by <paramref name="key"/> at <paramref name="issuedAt"/>.</summary>
    internal static string SignAssertion(ECDsa key, Guid identityId, DateTimeOffset issuedAt, string? jti = null) =>
        RawJwt(
            Es256,
            Claims(identityId, issuedAt, jti),
            input => key.SignData(input, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

    /// <summary>Base64url without padding, as JWT segments are written.</summary>
    internal static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The base64 body of a PEM document, without its header, footer or line breaks.</summary>
    internal static string PemBody(string pem) =>
        string.Concat(pem.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith("-----", StringComparison.Ordinal)));

    /// <summary>A slice from the middle of the key body: enough that its presence in a log is the key itself.</summary>
    internal static string KeySlice(string pem)
    {
        var body = PemBody(pem);
        body.Length.ShouldBeGreaterThan(80);

        return body.Substring(body.Length / 2, 32);
    }

    /// <summary>The claims segment of a signed JWT, read without verifying its signature.</summary>
    internal static JsonElement Payload(string jwt)
    {
        var segment = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
        segment = segment.PadRight(segment.Length + ((4 - (segment.Length % 4)) % 4), '=');
        using var document = JsonDocument.Parse(Convert.FromBase64String(segment));
        return document.RootElement.Clone();
    }

    /// <summary>Executes one owner statement.</summary>
    internal static async Task ExecuteAsync(
        DatabaseFixture fixture,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] values)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Runs one owner scalar query.</summary>
    internal static async Task<T> ScalarAsync<T>(
        DatabaseFixture fixture,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] values)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync(cancellationToken);
        return (T)Convert.ChangeType(result!, typeof(T), CultureInfo.InvariantCulture);
    }

    /// <summary>Reads the error code and raw body of a response, keeping the body for byte comparison.</summary>
    internal static async Task<(HttpStatusCode Status, string Code, string Body)> RefusalAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken = default)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        using var document = JsonDocument.Parse(body);
        var code = document.RootElement.GetProperty("error").GetProperty("code").GetString()!;

        return (response.StatusCode, code, body);
    }
}
