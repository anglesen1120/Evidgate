using System.Net.Http;
using System.Text;
using Evidgate.Modules.Identity.Options;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// AC3 on real Kestrel with a real database: the CI exchange burst is refused per client address over the shared
/// PostgreSQL budget, the address is the one a trusted proxy states and a direct caller's own address otherwise.
/// </summary>
[Trait("Category", "Docker")]
public sealed class IngressCiTokenTests(PostgresFixture postgres)
{
    private const int Limit = 3;

    private const string Route = "/v1/ci/token";

    private const string BadBody = "{\"ingest_token\":\"not-a-token\"}";

    [Fact]
    public async Task Ci_Token_Failure_Burst_From_One_Forwarded_Address_Is_429_While_Another_Address_Is_Not_Limited()
    {
        await using var database = await postgres.CreateMigratedDatabaseAsync();
        await using var host = await IngressKestrelHost.StartAsync(
            database,
            settings: Settings(trustedProxies: "127.0.0.1,::1"),
            configureServices: ConfigureCi);
        using var client = host.CreateClient();
        const string AddressA = "198.51.100.20";
        const string AddressB = "198.51.100.30";

        for (var attempt = 1; attempt <= Limit; attempt++)
        {
            using var admitted = await PostCiAsync(client, AddressA);
            Assert.Equal(401, (int)admitted.StatusCode);
        }

        using var refused = await PostCiAsync(client, AddressA);
        await IngressAssertions.AssertEnvelopeAsync(refused, 429, IngressAssertions.RateLimited, AddressA);
        IngressAssertions.RetryAfter(refused);

        // The other address is inside its own budget in the same window.
        using var other = await PostCiAsync(client, AddressB);
        Assert.Equal(401, (int)other.StatusCode);

        // The refused address stays refused for the rest of the window.
        using var again = await PostCiAsync(client, AddressA);
        await IngressAssertions.AssertEnvelopeAsync(again, 429, IngressAssertions.RateLimited, AddressA);
        IngressAssertions.RetryAfter(again);
    }

    [Fact]
    public async Task Untrusted_Proxy_Rotating_Forwarded_For_Does_Not_Escape_The_Ci_Exchange_Budget()
    {
        await using var database = await postgres.CreateMigratedDatabaseAsync();
        // The listed proxy is not the connecting client: loopback is not a trusted hop here, so the header is ignored.
        await using var host = await IngressKestrelHost.StartAsync(
            database,
            settings: Settings(trustedProxies: "203.0.113.9"),
            configureServices: ConfigureCi);
        using var client = host.CreateClient();

        for (var attempt = 1; attempt <= Limit; attempt++)
        {
            using var admitted = await PostCiAsync(client, $"198.51.100.{attempt}");
            Assert.Equal(401, (int)admitted.StatusCode);
        }

        using var refused = await PostCiAsync(client, "198.51.100.200");
        await IngressAssertions.AssertEnvelopeAsync(
            refused, 429, IngressAssertions.RateLimited, "198.51.100.200", "127.0.0.1", "::1");
        IngressAssertions.RetryAfter(refused);
    }

    private static async Task<HttpResponseMessage> PostCiAsync(HttpClient client, string forwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Route)
        {
            Content = new StringContent(BadBody, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    // The CI exchange answers not_configured before its limiter unless both secrets exist.
    private static void ConfigureCi(IServiceCollection services) =>
        services.PostConfigure<CiAuthOptions>(options =>
        {
            options.SigningKey = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
            options.Pepper = Convert.ToBase64String(Enumerable.Repeat((byte)8, 32).ToArray());
        });

    private static Dictionary<string, string?> Settings(string trustedProxies) => new(StringComparer.Ordinal)
    {
        ["EVIDGATE:ForwardedHeaders:KnownProxies"] = trustedProxies,
        ["EVIDGATE:Identity:RateLimits:CiExchangeLimit"] = "3",
        ["EVIDGATE:Identity:RateLimits:CiExchangeWindowSeconds"] = "3600",
        ["EVIDGATE:Identity:RateLimits:CiExchangeMaxKeys"] = "50000",
    };
}
