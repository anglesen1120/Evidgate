using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// What a caller gets for a request the framework cannot bind, over real routes and the real filters, and the rule
/// that keeps those answers independent of the compile-time request delegate generator: a route that binds a JSON
/// body or a typed query value stays on the runtime factory.
/// </summary>
[Trait("Category", "Docker")]
public sealed class RouteBindingTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) : IClassFixture<TenancyHostPool>
{
    private const string Json = "application/json";

    private sealed record Ids(Guid User, Guid Org, Guid Project);

    private sealed record Case(
        string Name, HttpMethod Method, string Url, string Answer, bool Anonymous = false, string? Body = null, string MediaType = Json);

    [Fact]
    public async Task Unbindable_requests_keep_their_answers()
    {
        var database = await fixture.SharedDatabaseAsync();
        await using var api = hosts.RealResolver(database);
        using var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("binding"));
        var ids = new Ids(user, org, await CreateProjectAsync(client, user, org, "binding"));
        Case[] cases = [.. BodyCases(ids), .. RouteAndQueryCases(ids)];

        var expected = new List<string>(cases.Length);
        var actual = new List<string>(cases.Length);
        foreach (var binding in cases)
        {
            expected.Add($"{binding.Name} -> {binding.Answer}");
            actual.Add($"{binding.Name} -> {await AnswerAsync(client, ids, binding)}");
        }

        TestContext.Current.TestOutputHelper?.WriteLine(string.Join('\n', actual));
        actual.ShouldBe(expected);
    }

    [Fact]
    public async Task Only_routes_the_generator_must_not_take_stay_on_the_runtime_factory()
    {
        var database = await fixture.SharedDatabaseAsync();
        await using var api = hosts.RealResolver(database);
        using var client = api.CreateClient();
        var isService = api.Services.GetRequiredService<IServiceProviderIsService>();
        var routes = api.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(route => route.Metadata.GetMetadata<IHttpMethodMetadata>() is not null)
            .ToList();

        var wrong = new List<string>();
        var bound = 0;
        foreach (var route in routes)
        {
            var generated = route.Metadata.GetOrderedMetadata<System.CodeDom.Compiler.GeneratedCodeAttribute>()
                .Any(code => code.Tool?.StartsWith("Microsoft.AspNetCore.Http.RequestDelegateGenerator", StringComparison.Ordinal) is true);
            var sensitive = route.Metadata.GetOrderedMetadata<IParameterBindingMetadata>()
                .Any(parameter => BindsBodyOrTypedQuery(route, parameter.ParameterInfo, parameter.Name, isService))
                || TakesTheTenantSetter(route);
            bound += sensitive ? 1 : 0;
            if (generated == sensitive)
            {
                wrong.Add($"{route.DisplayName}: generated={generated}, needs the runtime factory={sensitive}");
            }
        }

        // A host that stopped mapping a module would otherwise pass on whatever is left.
        routes.Count.ShouldBeGreaterThanOrEqualTo(200);
        bound.ShouldBeGreaterThanOrEqualTo(20);
        wrong.ShouldBeEmpty();
    }

    // Generated code would take the setter itself, outside the publisher allowlist.
    private static bool TakesTheTenantSetter(RouteEndpoint route) =>
        route.Metadata.GetMetadata<MethodInfo>()?.GetParameters()
            .Any(parameter => parameter.ParameterType == typeof(IRequestTenantContextSetter)) is true;

    private static bool BindsBodyOrTypedQuery(
        RouteEndpoint route, ParameterInfo parameter, string name, IServiceProviderIsService isService)
    {
        var type = parameter.ParameterType;
        return type != typeof(string)
            && type != typeof(HttpContext)
            && type != typeof(CancellationToken)
            && !isService.IsService(type)
            && !route.RoutePattern.Parameters.Any(segment => string.Equals(segment.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static Case[] BodyCases(Ids ids)
    {
        var project = $"/v1/projects/{ids.Project:D}";
        var target = $"{project}/deploy-targets/{Guid.CreateVersion7():D}";
        var projects = $"/v1/orgs/{ids.Org:D}/projects";
        var tooLarge = new string(' ', (1024 * 1024) + 1);

        return
        [
            new("body missing", HttpMethod.Patch, project, "400 request_invalid"),
            new("body missing, anonymous", HttpMethod.Patch, project, "400 request_invalid", Anonymous: true),
            new("body null", HttpMethod.Patch, project, "400 request_invalid", Body: "null"),
            new("body null, anonymous", HttpMethod.Patch, project, "400 request_invalid", Anonymous: true, Body: "null"),
            new("body empty, anonymous", HttpMethod.Patch, project, "400 request_invalid", Anonymous: true, Body: ""),
            new("body wrong content type", HttpMethod.Patch, project, "415 internal_error", Body: "{}", MediaType: "text/plain"),
            new("body not json", HttpMethod.Patch, project, "400 request_invalid", Body: "{"),
            new("body unknown field", HttpMethod.Post, projects, "201", Body: """{"name":"extra","slug":"extra","unknown":1}"""),
            new("body too large", HttpMethod.Patch, project, "413 payload_too_large", Body: tooLarge),
            new("element body null, anonymous", HttpMethod.Patch, target, "422 request_invalid", Anonymous: true, Body: "null"),
        ];
    }

    private static Case[] RouteAndQueryCases(Ids ids)
    {
        var versions = $"/v1/projects/{ids.Project:D}/ai-settings/versions";
        var projects = $"/v1/orgs/{ids.Org:D}/projects";
        const string Switch = "/v1/healing/switch";
        var summary = $"/v1/orgs/{ids.Org:D}/usage/summary";
        var diff = $"/v1/suite-revisions/{Guid.CreateVersion7():D}/diff";

        return
        [
            new("route uuid malformed", HttpMethod.Get, "/v1/projects/not-a-uuid", "400 request_invalid"),
            new("route uuid malformed, anonymous", HttpMethod.Get, "/v1/projects/not-a-uuid", "400 request_invalid", Anonymous: true),
            new("route number malformed", HttpMethod.Get, $"{versions}/abc", "404 not_found"),
            new("route number overflow", HttpMethod.Get, $"{versions}/99999999999", "404 not_found"),
            new("query uuid malformed", HttpMethod.Get, $"{Switch}?project_id=abc", "400 request_invalid"),
            new("query uuid empty", HttpMethod.Get, $"{Switch}?project_id=", "400 request_invalid"),
            new("query uuid repeated", HttpMethod.Get, $"{Switch}?project_id={ids.Project:D}&project_id={ids.Project:D}", "400 request_invalid"),
            new("query uuid empty, anonymous", HttpMethod.Get, $"{Switch}?project_id=", "400 request_invalid", Anonymous: true),
            new("usage query uuid empty", HttpMethod.Get, $"{summary}?project_id=", "400 request_invalid"),
            new("query number malformed", HttpMethod.Get, $"{projects}?limit=abc", "422 request_invalid"),
            new("query number repeated", HttpMethod.Get, $"{projects}?limit=1&limit=2", "422 request_invalid"),
            new("query required value missing", HttpMethod.Get, diff, "422 request_invalid"),
        ];
    }

    private static async Task<string> AnswerAsync(HttpClient client, Ids ids, Case binding)
    {
        using var request = new HttpRequestMessage(binding.Method, binding.Url);
        if (!binding.Anonymous)
        {
            TenancyApiFactory.Resolved(user: ids.User, orgHeader: ids.Org)(request.Headers);
        }

        request.Headers.Add("Idempotency-Key", NewKey());
        if (binding.Body is { } body)
        {
            request.Content = new StringContent(body, Encoding.UTF8);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(binding.MediaType);
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var status = (int)response.StatusCode;
        if (status < 400)
        {
            return $"{status}";
        }

        using var document = JsonDocument.Parse(string.IsNullOrEmpty(text) ? "{}" : text);
        var code = document.RootElement.TryGetProperty("error", out var error) ? error.GetProperty("code").GetString() : "(no envelope)";

        return $"{status} {code}";
    }
}
