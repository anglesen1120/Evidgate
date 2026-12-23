using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Evidgate.Api.OperatorIngress;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// The operator routes that change the AI configuration (the platform healing switch and the daily ceiling) and the
/// composed AI view, seen from a caller the host does not admit. The write routes need a signed-in operator session, so
/// an anonymous caller is refused at the gate, a caller a substitute gate lets in still has no session and is refused by
/// the handler, a request on another host is a 404, and none of them stores a row. The signed-in paths are covered
/// with a real session in the Identity suite.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OperatorHealingSwitchEndpointTests
{
    private const string OperatorOrigin = "https://operator.evidgate.test";

    private static readonly Guid OperatorId = Guid.CreateVersion7();

    private readonly PostgresFixture _postgres;

    public OperatorHealingSwitchEndpointTests(PostgresFixture postgres) => _postgres = postgres;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Dictionary<string, string?> OperatorConfiguration => new(StringComparer.Ordinal)
    {
        ["EVIDGATE:Operator:Origin"] = OperatorOrigin,
    };

    private static HttpClient Client(EvidgateApiFactory factory, string origin = OperatorOrigin)
    {
        var client = factory.CreateClient();
        client.BaseAddress = new Uri(origin);
        return client;
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string? json)
    {
        var request = new HttpRequestMessage(method, path);
        if (json is not null)
        {
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        }

        return request;
    }

    /// <summary>A gate that permits every request and stamps a principal, standing in for a staff gate.</summary>
    private sealed class PermitGate(Guid userId) : IOperatorGate
    {
        public ValueTask<bool> IsOperatorAsync(HttpContext httpContext)
        {
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId.ToString("D"))],
                authenticationType: "operator-test"));
            return ValueTask.FromResult(true);
        }
    }

    /// <summary>The default gate answers 401 <c>unauthenticated</c> and writes no row.</summary>
    [Fact]
    public async Task The_default_gate_denies_the_system_switch()
    {
        await using var connectionString = await _postgres.CreateMigratedDatabaseAsync();
        var admin = _postgres.AdminConnectionString(connectionString.Name);

        await using var factory = new EvidgateApiFactory(connectionString, extraConfiguration: OperatorConfiguration);
        using var client = Client(factory);

        using var response = await client.PostAsJsonAsync(
            "/internal/operator/healing/switch", new { mode = "shadow", reason = "V1 posture" }, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(response)).ShouldBe("unauthenticated");
        await AssertNothingStoredAsync(admin);
    }

    /// <summary>
    /// The body is read inside the handler, after the gate: an anonymous caller sending a body that is not even JSON
    /// still gets 401, so the route never parses untrusted input before it is admitted.
    /// </summary>
    [Fact]
    public async Task The_gate_decides_before_the_body_is_parsed()
    {
        await using var connectionString = await _postgres.CreateMigratedDatabaseAsync();

        await using var factory = new EvidgateApiFactory(connectionString, extraConfiguration: OperatorConfiguration);
        using var client = Client(factory);

        using var content = new StringContent("{not json at all", System.Text.Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/internal/operator/healing/switch", content, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(response)).ShouldBe("unauthenticated");
    }

    /// <summary>
    /// An anonymous caller is 401 on each AI route whatever it sends: without If-Match, with a malformed one, or with a
    /// body the handler could not parse. No route answers 428 or 400 to a caller it has not admitted.
    /// </summary>
    [Theory]
    [InlineData("GET", "/internal/operator/ai", null, null)]
    [InlineData("PUT", "/internal/operator/ai-spend/global-cap", """{"daily_cap_micro":1000}""", null)]
    [InlineData("PUT", "/internal/operator/ai-spend/global-cap", """{"daily_cap_micro":1000}""", "*")]
    [InlineData("POST", "/internal/operator/healing/switch", """{"mode":"disabled","reason":"stop"}""", null)]
    [InlineData("POST", "/internal/operator/healing/switch", """{"mode":"disabled","reason":"stop"}""", "\"0\"")]
    public async Task An_anonymous_caller_is_refused_on_every_ai_route(string method, string path, string? json, string? ifMatch)
    {
        await using var connectionString = await _postgres.CreateMigratedDatabaseAsync();
        var admin = _postgres.AdminConnectionString(connectionString.Name);

        await using var factory = new EvidgateApiFactory(connectionString, extraConfiguration: OperatorConfiguration);
        using var client = Client(factory);
        using var request = Request(new HttpMethod(method), path, json);
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await client.SendAsync(request, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(response)).ShouldBe("unauthenticated");
        await AssertNothingStoredAsync(admin);
    }

    /// <summary>
    /// A request whose host is not the operator origin is a 404 on every AI route, before the gate is asked and
    /// whatever gate is installed, so the routes do not exist on the public host.
    /// </summary>
    [Theory]
    [InlineData("GET", "/internal/operator/ai")]
    [InlineData("PUT", "/internal/operator/ai-spend/global-cap")]
    [InlineData("POST", "/internal/operator/healing/switch")]
    public async Task A_request_on_another_host_is_not_found(string method, string path)
    {
        await using var connectionString = await _postgres.CreateMigratedDatabaseAsync();
        var admin = _postgres.AdminConnectionString(connectionString.Name);

        await using var factory = new EvidgateApiFactory(
            connectionString,
            configureServices: services => services.AddSingleton<IOperatorGate>(new PermitGate(OperatorId)),
            extraConfiguration: OperatorConfiguration);
        using var client = Client(factory, "https://app.evidgate.test");
        using var request = Request(new HttpMethod(method), path, method == "GET" ? null : """{"mode":"shadow"}""");
        request.Headers.TryAddWithoutValidation("If-Match", "\"0\"");

        using var response = await client.SendAsync(request, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ErrorCodeAsync(response)).ShouldBe("not_found");
        await AssertNothingStoredAsync(admin);
    }

    /// <summary>
    /// A gate that lets a request in does not make it a session: the handler still finds no operator session even with
    /// a well-formed precondition and answers 401, and it stores nothing. A principal from the gate is not an operator,
    /// so it cannot read the view, set the switch or lower the ceiling.
    /// </summary>
    [Theory]
    [InlineData("GET", "/internal/operator/ai", null, null)]
    [InlineData("PUT", "/internal/operator/ai-spend/global-cap", """{"daily_cap_micro":1000}""", "\"00000000-0000-0000-0000-000000000001\"")]
    [InlineData("POST", "/internal/operator/healing/switch", """{"mode":"shadow","reason":"V1 posture"}""", "\"0\"")]
    public async Task A_caller_the_gate_admits_without_a_session_is_refused_and_stores_nothing(
        string method, string path, string? json, string? ifMatch)
    {
        await using var connectionString = await _postgres.CreateMigratedDatabaseAsync();
        var admin = _postgres.AdminConnectionString(connectionString.Name);

        await using var factory = new EvidgateApiFactory(
            connectionString,
            configureServices: services => services.AddSingleton<IOperatorGate>(new PermitGate(OperatorId)),
            extraConfiguration: OperatorConfiguration);
        using var client = Client(factory);
        using var request = Request(new HttpMethod(method), path, json);
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await client.SendAsync(request, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(response)).ShouldBe("unauthenticated");
        await AssertNothingStoredAsync(admin);
    }

    /// <summary>No refused request may leave a trace: no switch row, no operator audit row, no published setting.</summary>
    private static async Task AssertNothingStoredAsync(string adminConnectionString)
    {
        (await CountAsync(adminConnectionString,
            "select count(*) from public.healing_switch where scope = 'system'")).ShouldBe(0L);
        (await CountAsync(adminConnectionString, "select count(*) from public.platform_operator_audit")).ShouldBe(0L);
        (await CountAsync(adminConnectionString, "select count(*) from public.platform_setting_revision")).ShouldBe(0L);
    }

    private static async Task<long> CountAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Token), cancellationToken: Token);

        return document.RootElement.TryGetProperty("error", out var error)
            ? error.GetProperty("code").GetString()
            : null;
    }
}
