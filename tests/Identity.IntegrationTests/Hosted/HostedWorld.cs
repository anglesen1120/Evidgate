using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Testing;
using Identity.IntegrationTests.Agents;
using Identity.IntegrationTests.Operators.Http;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Hosted;

/// <summary>One created worker with the private key its create call answered.</summary>
internal sealed class TestWorker(Guid id, ECDsa key, string privateKeyPem) : IDisposable
{
    internal Guid Id { get; } = id;

    internal ECDsa Key { get; } = key;

    internal string PrivateKeyPem { get; } = privateKeyPem;

    public void Dispose() => Key.Dispose();
}

/// <summary>
/// The real host with both ingresses, one seeded organization and one signed-in operator, on a clock at real time so
/// the database's own expiry and sign-in age agree with it.
/// </summary>
internal sealed class HostedWorld : IAsyncDisposable
{
    internal const string Audience = "urn:evidgate:hosted-workers:token";

    internal const string Workers = "/internal/operator/hosted-workers";

    private HostedWorld(
        DatabaseFixture fixture,
        OperatorHttpTestHost host,
        HttpClient operatorClient,
        HttpClient tenantClient,
        SignedInOperator signed,
        string subject,
        Guid operatorId,
        Guid org,
        Guid project)
    {
        Fixture = fixture;
        Host = host;
        OperatorClient = operatorClient;
        TenantClient = tenantClient;
        Signed = signed;
        Subject = subject;
        OperatorId = operatorId;
        Org = org;
        Project = project;
    }

    internal DatabaseFixture Fixture { get; }

    internal OperatorHttpTestHost Host { get; }

    internal HttpClient OperatorClient { get; }

    internal HttpClient TenantClient { get; }

    internal SignedInOperator Signed { get; }

    internal string Subject { get; }

    internal Guid OperatorId { get; }

    internal Guid Org { get; }

    internal Guid Project { get; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<HostedWorld> CreateAsync(DatabaseFixture fixture)
    {
        var (org, project) = await fixture.SeedProjectAsync(cancellationToken: Token);
        var now = DateTimeOffset.UtcNow;
        var host = new OperatorHttpTestHost(
            fixture,
            tenantSurface: true,
            clockStart: now,
            assuranceCheckedOn: now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var subject = "operator-" + Guid.CreateVersion7().ToString("N");
        await host.SeedOperatorAsync(subject);
        var operatorClient = host.CreateOperatorClient();
        var signed = await host.SignInAsync(operatorClient, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        return new HostedWorld(
            fixture, host, operatorClient, host.CreateTenantClient(), signed, subject, operatorId, org, project);
    }

    internal async Task<HttpResponseMessage> SendOperatorAsync(
        HttpMethod method, string path, SignedInOperator? signed, string? json = null, string? requestId = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (signed is not null)
        {
            request.Headers.Add("Cookie", signed.CookieHeader);
            request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
            request.Headers.Add("X-XSRF-TOKEN", signed.XsrfToken);
        }

        if (requestId is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Request-Id", requestId);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return await OperatorClient.SendAsync(request, Token);
    }

    internal static string CreateBody(string name, int validHours) =>
        new JsonObject { ["name"] = name, ["valid_hours"] = validHours }.ToJsonString();

    internal async Task<TestWorker> CreateWorkerAsync(string name = "worker", int validHours = 24)
    {
        using var response = await SendOperatorAsync(HttpMethod.Post, Workers, Signed, CreateBody(name, validHours));
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        using var body = JsonDocument.Parse(text);
        var pem = body.RootElement.GetProperty("private_key").GetString()!;
        var key = ECDsa.Create();
        key.ImportFromPem(pem);
        return new TestWorker(body.RootElement.GetProperty("id").GetGuid(), key, pem);
    }

    internal Task<HttpResponseMessage> RevokeAsync(Guid workerId, SignedInOperator? signed = null, string? requestId = null) =>
        SendOperatorAsync(HttpMethod.Post, $"{Workers}/{workerId:D}/revoke", signed ?? Signed, requestId: requestId);

    internal string Assertion(ECDsa key, Guid subject, string audience = Audience, string? jti = null)
    {
        var claims = AgentTestHarness.Claims(subject, Host.Clock.GetUtcNow(), jti);
        claims["aud"] = audience;
        return AgentTestHarness.RawJwt(
            AgentTestHarness.Es256,
            claims,
            input => key.SignData(input, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    internal Task<HttpResponseMessage> ExchangeAsync(string assertion) =>
        AgentTestHarness.SendAsync(
            TenantClient,
            HttpMethod.Post,
            "/v1/hosted-workers/token",
            new JsonObject { ["assertion"] = assertion },
            requestId: AgentTestHarness.RefusalRequestId,
            cancellationToken: Token);

    internal async Task<string> WorkerTokenAsync(TestWorker worker)
    {
        using var response = await ExchangeAsync(Assertion(worker.Key, worker.Id));
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        using var body = JsonDocument.Parse(text);
        return body.RootElement.GetProperty("token").GetString()!;
    }

    internal async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] values)
    {
        await using var connection = new NpgsqlConnection(Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync(Token);
        return (T)Convert.ChangeType(result!, typeof(T), CultureInfo.InvariantCulture);
    }

    public async ValueTask DisposeAsync()
    {
        OperatorClient.Dispose();
        TenantClient.Dispose();
        await Host.DisposeAsync();
    }
}
