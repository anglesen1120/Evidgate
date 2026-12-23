using System.Net.Http;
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
        "Host=127.0.0.1;Port=1;Username=evidgate_app;Database=evidgate;Timeout=2";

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
    public async Task An_Exhausted_Address_With_An_Old_Session_Cookie_Still_Reaches_Anonymous_Routes()
    {
        await using var host = await StartAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:ForwardedHeaders:KnownProxies"] = "127.0.0.1,::1",
            ["EVIDGATE:Api:Ingress:AuthFailurePermits"] = "1",
            ["EVIDGATE:Api:Ingress:AddressWindowSeconds"] = "60",
        });
        using var client = host.CreateClient();

        // Anonymous routes look no credential up, so they neither count one nor turn one away.
        for (var i = 0; i < 3; i++)
        {
            using var browsing = await SendAsync(
                client, "GET", "/openapi/v1.json", AddressA, credential: false, staleCookie: true);
            Assert.Equal(200, (int)browsing.StatusCode);
        }

        using var first = await SendAsync(client, "GET", "/v1/me", AddressA, credential: true);
        Assert.Equal(401, (int)first.StatusCode);
        using var refused = await SendAsync(client, "GET", "/v1/me", AddressA, credential: true);
        await IngressAssertions.AssertEnvelopeAsync(refused, 429, IngressAssertions.RateLimited, AddressA);

        using var after = await SendAsync(
            client, "GET", "/openapi/v1.json", AddressA, credential: false, staleCookie: true);
        Assert.Equal(200, (int)after.StatusCode);
    }

    [Fact]
    public async Task A_Session_Store_Outage_Charges_No_Address()
    {
        await using var host = await StartAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:ForwardedHeaders:KnownProxies"] = "127.0.0.1,::1",
            ["EVIDGATE:Api:Ingress:AuthFailurePermits"] = "1",
            ["EVIDGATE:Api:Ingress:AddressWindowSeconds"] = "60",
        });
        using var client = host.CreateClient();

        // A cookie of the minted shape reaches the store, which cannot answer: 503 every time, never 429.
        for (var i = 0; i < 3; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/me");
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", AddressA);
            request.Headers.TryAddWithoutValidation("Cookie", $"__Host-evidgate_session={new string('A', 43)}");
            using var answer = await client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(503, (int)answer.StatusCode);
        }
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

    [Fact]
    public async Task AuthFailure_Budget_Admits_Again_After_The_Retry_After_Window()
    {
        await using var host = await StartAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:ForwardedHeaders:KnownProxies"] = "127.0.0.1,::1",
            ["EVIDGATE:Api:Ingress:AuthFailurePermits"] = "1",
            ["EVIDGATE:Api:Ingress:AddressWindowSeconds"] = "5",
        });
        using var client = host.CreateClient();

        using var first = await SendAsync(client, "GET", "/v1/me", AddressA, credential: true);
        Assert.Equal(401, (int)first.StatusCode);
        using var refused = await SendAsync(client, "GET", "/v1/me", AddressA, credential: true);
        await IngressAssertions.AssertEnvelopeAsync(refused, 429, IngressAssertions.RateLimited, AddressA);
        var retryAfter = IngressAssertions.RetryAfter(refused);
        Assert.Equal(5, retryAfter);

        await Task.Delay(
            TimeSpan.FromSeconds(retryAfter) + TimeSpan.FromMilliseconds(250),
            TestContext.Current.CancellationToken);

        using var after = await SendAsync(client, "GET", "/v1/me", AddressA, credential: true);
        Assert.Equal(401, (int)after.StatusCode);
    }

    [Fact]
    public async Task Forwarded_For_From_An_Untrusted_Proxy_Does_Not_Escape_The_Address_Budget()
    {
        await using var host = await StartAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:ForwardedHeaders:KnownProxies"] = "203.0.113.9",
            ["EVIDGATE:Api:Ingress:AuthFailurePermits"] = "1",
            ["EVIDGATE:Api:Ingress:AddressWindowSeconds"] = "60",
        });
        using var client = host.CreateClient();

        using var first = await SendAsync(client, "GET", "/v1/me", AddressA, credential: true);
        Assert.Equal(401, (int)first.StatusCode);

        // Loopback is not a trusted hop here, so the rotated header cannot open a second address partition.
        using var second = await SendAsync(client, "GET", "/v1/me", AddressB, credential: true);
        await IngressAssertions.AssertEnvelopeAsync(
            second, 429, IngressAssertions.RateLimited, AddressA, AddressB, "127.0.0.1", "::1");
        IngressAssertions.RetryAfter(second);
    }

    private static Task<IngressKestrelHost> StartAsync(IReadOnlyDictionary<string, string?> settings) =>
        IngressKestrelHost.StartAsync(DeadConnectionString, settings);

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, string method, string path, string address, bool credential, bool staleCookie = false)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", address);
        if (credential)
        {
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer not-a-token");
        }

        if (staleCookie)
        {
            request.Headers.TryAddWithoutValidation("Cookie", "__Host-evidgate_session=long-gone");
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
