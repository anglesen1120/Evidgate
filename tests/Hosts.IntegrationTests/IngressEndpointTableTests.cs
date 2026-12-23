using Evidgate.BuildingBlocks.Contracts.Validation;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// AC1: every mutating route declares its own body limit, so no route reaches a handler under the host default
/// without a recorded decision. The endpoint table of the real Api is walked; the only exclusion is the test host's
/// own transport-probe route, which is not part of the product.
/// </summary>
public sealed class IngressEndpointTableTests
{
    private const string DeadConnectionString =
        "Host=127.0.0.1;Port=1;Username=evidgate_app;Password=y;Database=evidgate;Timeout=2";

    private const string TransportProbeRoute = "/v1/test/transport";

    [Fact]
    public async Task Every_Mutating_Endpoint_Declares_A_Body_Limit()
    {
        await using var host = await IngressKestrelHost.StartAsync(DeadConnectionString);
        var endpoints = host.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();

        var offenders = new List<string>();
        var checkedCount = 0;
        foreach (var endpoint in endpoints)
        {
            var template = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/');
            if (template == TransportProbeRoute)
            {
                continue;
            }

            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"];
            foreach (var method in methods.Where(IsMutating))
            {
                checkedCount++;
                if (endpoint.Metadata.GetMetadata<RequestBodyLimitMetadata>() is null)
                {
                    offenders.Add($"{method} {template}");
                }
            }
        }

        Assert.True(checkedCount > 100, $"the endpoint table must hold the Api's mutating routes, found {checkedCount}");
        Assert.True(
            offenders.Count == 0,
            "mutating endpoints without RequestBodyLimitMetadata (add WithJsonBodyLimit/WithoutRequestBody):\n"
                + string.Join('\n', offenders));
    }

    private static bool IsMutating(string method) =>
        method is "POST" or "PUT" or "PATCH" or "DELETE";
}
