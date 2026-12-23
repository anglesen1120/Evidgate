using System.Net.Http;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// A mutating request looks its session cookie up before the tenant filter runs; that refusal must count against
/// the address too, or the method of a guess decides whether it is bounded.
/// </summary>
[Trait("Category", "Docker")]
public sealed class IngressCookieGuessingTests(PostgresFixture postgres)
{
    [Theory]
    [InlineData("POST", "/v1/roles")]
    [InlineData("PATCH", "/v1/roles/00000000-0000-0000-0000-000000000001")]
    [InlineData("GET", "/v1/me")]
    public async Task A_Refused_Cookie_On_A_Mutation_Spends_The_AuthFailure_Budget(string method, string path)
    {
        await using var database = await postgres.CreateMigratedDatabaseAsync();
        await using var host = await IngressKestrelHost.StartAsync(
            database,
            settings: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["EVIDGATE:Api:Ingress:AuthFailurePermits"] = "2",
                ["EVIDGATE:Api:Ingress:AddressWindowSeconds"] = "60",
                ["EVIDGATE:Session:Pepper"] = Convert.ToBase64String(new byte[32]),
            });
        using var client = host.CreateClient();

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            using var refusedCredential = await SendAsync(client, method, path);
            Assert.Equal(401, (int)refusedCredential.StatusCode);
        }

        using var overBudget = await SendAsync(client, method, path);
        await IngressAssertions.AssertEnvelopeAsync(overBudget, 429, IngressAssertions.RateLimited, "127.0.0.1", "::1");
        IngressAssertions.RetryAfter(overBudget);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.TryAddWithoutValidation("Cookie", $"__Host-evidgate_session={new string('A', 43)}");
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
