using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// Every served route that refuses an unknown session cookie counts the refusal against the address, whether the
/// middleware, the tenant filter or a handler looked it up; otherwise the choice of route decides whether a guess
/// is bounded. A route that answers something else than 401 before it judges the cookie is not covered.
/// </summary>
[Trait("Category", "Docker")]
public sealed class IngressCookieGuessingTests(PostgresFixture postgres)
{
    // Holds its own PostgreSQL throttle.
    private const string OwnThrottle = "GET /v1/auth/link/pending";

    [Fact]
    public async Task Every_Route_That_Refuses_A_Cookie_Spends_The_AuthFailure_Budget()
    {
        await using var database = await postgres.CreateMigratedDatabaseAsync();
        await using var host = await IngressKestrelHost.StartAsync(
            database,
            settings: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["EVIDGATE:ForwardedHeaders:KnownProxies"] = "127.0.0.1,::1",
                ["EVIDGATE:Api:Ingress:AuthFailurePermits"] = "1",
                ["EVIDGATE:Api:Ingress:AddressWindowSeconds"] = "3600",
                ["EVIDGATE:Api:Ingress:MaxAddressPartitions"] = "1048576",
                ["EVIDGATE:Session:Pepper"] = Convert.ToBase64String(new byte[32]),
            });
        using var client = host.CreateClient();

        var judged = new HashSet<string>(StringComparer.Ordinal);
        var unbounded = new List<string>();
        var address = 0;
        foreach (var endpoint in host.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var template = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/');
            if (!template.StartsWith("/v1/", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
            {
                var path = Regex.Replace(
                    template,
                    @"\{[^}]+\}",
                    match => match.Value.Contains(":int", StringComparison.Ordinal) ? "1" : Guid.NewGuid().ToString("D"));

                // Two addresses can share a partition; a first answer of 429 moves on to another one.
                var (from, first) = (string.Empty, 429);
                for (var attempt = 0; attempt < 3 && first == 429; attempt++)
                {
                    address++;
                    from = $"198.18.{address / 250}.{(address % 250) + 1}";
                    first = await SendAsync(client, method, path, from);
                }

                var name = $"{method} {template}";
                if (first != 401 || name == OwnThrottle)
                {
                    continue;
                }

                judged.Add(name);
                var second = await SendAsync(client, method, path, from);
                if (second != 429)
                {
                    unbounded.Add($"{name} => {second}");
                }
            }
        }

        Assert.True(unbounded.Count == 0, "refused cookies not counted:\n" + string.Join('\n', unbounded));
        Assert.Superset(
            new HashSet<string>(StringComparer.Ordinal) { "GET /v1/auth/sessions", "GET /v1/me", "POST /v1/roles" },
            judged);
    }

    private static async Task<int> SendAsync(HttpClient client, string method, string path, string from)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", from);
        request.Headers.TryAddWithoutValidation("Cookie", $"__Host-evidgate_session={new string('A', 43)}");
        if (method is "POST" or "PUT" or "PATCH")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        return (int)response.StatusCode;
    }
}
