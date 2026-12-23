using System.Net.Http;
using System.Text;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// The per-address in-process budgets on real Kestrel: an address that keeps presenting refused credentials is
/// turned away with 429 before the credential is looked up, another address and credential-less requests are not,
/// health and metrics are never limited, and the OpenAPI document spends the anonymous per-address budget.
/// </summary>
public sealed class IngressAddressBudgetTests
{
    private const string DeadConnectionString =
        "Host=127.0.0.1;Port=1;Username=evidgate_app;Password=y;Database=evidgate;Timeout=2";

    private const int AuthFailurePermits = 3;

    private const string AddressA = "198.51.100.40";

    private const string AddressB = "198.51.100.50";

    [Fact]
    public async Task Bad_Credentials_Exhaust_The_AuthFailure_Budget_For_Credentialed_Requests_Of_One_Address()
    {
        await using var host = await StartAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:ForwardedHeaders:KnownProxies"] = "127.0.0.1,::1",
            ["EVIDGATE:Api:Ingress:AuthFailurePermits"] = "3",
            ["EVIDGATE:Api:Ingress:AddressWindowSeconds"] = "60",
        });
        using var client = host.CreateClient();

        for (var attempt = 1; attempt <= AuthFailurePermits; attempt++)
        {
            using var asked = await SendAsync(client, "GET", "/v1/me", AddressA, credential: true);
            Assert.Equal(401, (int)asked.StatusCode);
        }

        using var refused = await SendAsync(client, "GET", "/v1/me", AddressA, credential: true);
        await IngressAssertions.AssertEnvelopeAsync(refused, 429, IngressAssertions.RateLimited, AddressA);
        IngressAssertions.RetryAfter(refused);

        using var other = await SendAsync(client, "GET", "/v1/me", AddressB, credential: true);
        Assert.Equal(401, (int)other.StatusCode);

        // A request that presents no credential never spends the credential-failure budget.
        using var anonymous = await SendAsync(client, "GET", "/v1/me", AddressA, credential: false);
        Assert.Equal(401, (int)anonymous.StatusCode);

        // Health and metrics bypass the address budgets even for the throttled address with a credential.
        using var health = await SendAsync(client, "GET", "/internal/health/live", AddressA, credential: true);
        Assert.Equal(200, (int)health.StatusCode);
        using var metrics = await SendAsync(client, "GET", "/metrics", AddressA, credential: true);
        Assert.NotEqual(429, (int)metrics.StatusCode);
    }

    [Fact]
    public async Task Invalid_Body_With_A_Bad_Credential_Spends_The_AuthFailure_Budget()
    {
        await using var host = await StartAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:ForwardedHeaders:KnownProxies"] = "127.0.0.1,::1",
            ["EVIDGATE:Api:Ingress:AuthFailurePermits"] = "1",
            ["EVIDGATE:Api:Ingress:AddressWindowSeconds"] = "60",
        });
        using var client = host.CreateClient();

        // The invalid body is refused 422 before authentication; the request still presented a credential to nobody.
        using var invalid = await SendAsync(client, "POST", "/v1/roles", AddressA, credential: true, json: "{}");
        Assert.Equal(422, (int)invalid.StatusCode);

        using var refused = await SendAsync(client, "GET", "/v1/me", AddressA, credential: true);
        await IngressAssertions.AssertEnvelopeAsync(refused, 429, IngressAssertions.RateLimited, AddressA);
        IngressAssertions.RetryAfter(refused);
    }

    [Fact]
    public async Task OpenApi_Document_Spends_The_Anonymous_Budget_Per_Address()
    {
        await using var host = await StartAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:ForwardedHeaders:KnownProxies"] = "127.0.0.1,::1",
            ["EVIDGATE:Api:Ingress:AnonymousPermits"] = "1",
            ["EVIDGATE:Api:Ingress:AddressWindowSeconds"] = "60",
        });
        using var client = host.CreateClient();

        using var first = await SendAsync(client, "GET", "/openapi/v1.json", AddressA, credential: false);
        Assert.Equal(200, (int)first.StatusCode);

        using var refused = await SendAsync(client, "GET", "/openapi/v1.json", AddressA, credential: false);
        await IngressAssertions.AssertEnvelopeAsync(refused, 429, IngressAssertions.RateLimited, AddressA);
        IngressAssertions.RetryAfter(refused);

        using var other = await SendAsync(client, "GET", "/openapi/v1.json", AddressB, credential: false);
        Assert.Equal(200, (int)other.StatusCode);
    }

    private static Task<IngressKestrelHost> StartAsync(IReadOnlyDictionary<string, string?> settings) =>
        IngressKestrelHost.StartAsync(DeadConnectionString, settings);

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, string method, string path, string address, bool credential, string? json = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", address);
        if (credential)
        {
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer not-a-token");
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
