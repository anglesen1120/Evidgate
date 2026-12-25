using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Evidgate.Api.OperatorIngress;
using Evidgate.Modules.Usage.Application.GateMetrics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The two operator gate-metric routes behind the operator ingress and a test gate substitute.</summary>
[Trait("Category", "Docker")]
public sealed class GateMetricRouteTests
{
    private readonly PostgresTenancyFixture _fixture;

    public GateMetricRouteTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task UnauthenticatedIs401()
    {
        var database = await _fixture.SharedDatabaseAsync();
        using var host = CreateHost(database, OperatorGateMode.Denied);
        using var client = CreateOperatorClient(host);

        var response = await client.GetAsync("/internal/operator/gate-metrics", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task TenantAdminAndCiTokenAreRefusedByTheRealGate()
    {
        var database = await _fixture.SharedDatabaseAsync();
        using var host = CreateHost(database, OperatorGateMode.Denied);
        using var tenantHostClient = host.CreateClient();
        using var client = CreateOperatorClient(host);
        var admin = Guid.CreateVersion7();
        var org = await RegistryApi.CreateOrgAsync(tenantHostClient, admin, Unique.Slug("gate-ops"));

        // Off the operator origin the routes do not exist.
        using var offOrigin = await tenantHostClient.GetAsync(
            "/internal/operator/gate-metrics", TestContext.Current.CancellationToken);
        offOrigin.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        foreach (var caller in new[]
        {
            TenancyApiFactory.Resolved(user: admin, orgHeader: org),
            TenancyApiFactory.Resolved(
                serviceOrg: org, serviceProject: Guid.CreateVersion7(), servicePermissions: ["run:create"]),
        })
        {
            // Tenant credentials give no operator principal today, so they stop at 401.
            using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/operator/gate-metrics");
            caller(request.Headers);
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        // A caller that does carry a principal, but not the operator grant, is refused too.
        var context = await host.Server.SendAsync(
            http =>
            {
                http.Request.Method = "GET";
                http.Request.Scheme = "https";
                http.Request.Host = new HostString(new Uri(UsageReadsWorld.OperatorOrigin).Host);
                http.Request.Path = "/internal/operator/gate-metrics";
                http.User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, admin.ToString("D"))],
                    authenticationType: "tenant-test"));
            },
            TestContext.Current.CancellationToken);
        context.Response.StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task UnknownGatePathIs404()
    {
        var database = await _fixture.SharedDatabaseAsync();
        using var host = CreateHost(database, OperatorGateMode.Permitted);
        using var client = CreateOperatorClient(host);

        var response = await client.GetAsync("/internal/operator/gate-metrics/g9/latest", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task BadGateQueryIs422()
    {
        var database = await _fixture.SharedDatabaseAsync();
        using var host = CreateHost(database, OperatorGateMode.Permitted);
        using var client = CreateOperatorClient(host);

        foreach (var url in new[]
        {
            "/internal/operator/gate-metrics?gate=g9",
            "/internal/operator/gate-metrics?gate=bogus",
            "/internal/operator/gate-metrics?limit=0",
            "/internal/operator/gate-metrics?limit=201",
            "/internal/operator/gate-metrics?limit=abc",
            "/internal/operator/gate-metrics?from=2025-13-01",
            "/internal/operator/gate-metrics?to=not-a-date",
            "/internal/operator/gate-metrics?from=2025-01-13&to=2025-01-06",
            "/internal/operator/gate-metrics?cursor=not-a-cursor",
        })
        {
            var (status, body) = await GetAsync(client, url);
            status.ShouldBe(HttpStatusCode.UnprocessableEntity, url);
            using var document = JsonDocument.Parse(body);
            document.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("request_invalid");
        }
    }

    [Fact]
    public async Task BadMetricIs422()
    {
        var database = await _fixture.SharedDatabaseAsync();
        using var host = CreateHost(database, OperatorGateMode.Permitted);
        using var client = CreateOperatorClient(host);

        var (status, body) = await GetAsync(client, "/internal/operator/gate-metrics?metric=g1_bogus");

        status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("request_invalid");
        document.RootElement.GetProperty("error").GetProperty("details")[0].GetProperty("path").GetString()
            .ShouldBe("metric");
    }

    [Fact]
    public async Task NoSnapshotIsEmptyList()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        using var host = CreateHost(database, OperatorGateMode.Permitted);
        using var client = CreateOperatorClient(host);

        var (status, body) = await GetAsync(client, "/internal/operator/gate-metrics");
        status.ShouldBe(HttpStatusCode.OK);
        using var page = JsonDocument.Parse(body);
        page.RootElement.GetProperty("items").GetArrayLength().ShouldBe(0);
        page.RootElement.GetProperty("next_cursor").ValueKind.ShouldBe(JsonValueKind.Null);

        foreach (var gate in new[] { "g1", "g2", "g3" })
        {
            var (latestStatus, latestBody) = await GetAsync(
                client,
                $"/internal/operator/gate-metrics/{gate}/latest");
            latestStatus.ShouldBe(HttpStatusCode.OK, gate);
            using var report = JsonDocument.Parse(latestBody);
            report.RootElement.GetProperty("gate").GetString().ShouldBe(gate);
            report.RootElement.GetProperty("metrics").GetArrayLength().ShouldBe(0);
            report.RootElement.GetProperty("computed_at").ValueKind.ShouldBe(JsonValueKind.Null);
            var clauses = report.RootElement.GetProperty("clauses");
            clauses.GetArrayLength().ShouldBeGreaterThan(0);
            if (gate is "g2" or "g3")
            {
                foreach (var clause in clauses.EnumerateArray())
                {
                    clause.GetProperty("observed").ValueKind.ShouldBe(JsonValueKind.Null);
                    clause.GetProperty("result").ValueKind.ShouldBe(JsonValueKind.Null);
                }
            }
        }
    }

    [Fact]
    public async Task OperatorReadsASeededSnapshot()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        var activeId = Guid.CreateVersion7();
        var exportId = Guid.CreateVersion7();
        await GateMetricTestSupport.InsertViaDefinerAsync(
            _fixture,
            database,
            GateMetricTestSupport.RowJson(activeId, "g1_active_teams", value: 2m, numerator: 2m, sampleCountsJson: "{\"external_filter\":\"not_configured\",\"teams\":2,\"weeks\":52}"),
            GateMetricTestSupport.RowJson(exportId, "g1_exports", value: null, reason: "export_not_recorded", sampleCountsJson: "{\"external_filter\":\"not_configured\",\"teams_exported\":0}"));

        using var host = CreateHost(database, OperatorGateMode.Permitted);
        using var client = CreateOperatorClient(host);

        var (status, body) = await GetAsync(client, "/internal/operator/gate-metrics");
        status.ShouldBe(HttpStatusCode.OK);
        using var page = JsonDocument.Parse(body);
        var items = page.RootElement.GetProperty("items").EnumerateArray().ToList();
        items.Count.ShouldBe(2);
        var active = items.Single(item => item.GetProperty("metric").GetString() == "g1_active_teams");
        active.GetProperty("gate").GetString().ShouldBe("g1");
        active.GetProperty("period").GetProperty("start").GetString().ShouldBe("2025-01-06");
        active.GetProperty("period").GetProperty("end").GetString().ShouldBe("2025-01-13");
        active.GetProperty("value").GetDecimal().ShouldBe(2m);
        active.GetProperty("numerator").GetDecimal().ShouldBe(2m);
        active.GetProperty("sample_counts").GetProperty("teams").GetInt32().ShouldBe(2);
        active.GetProperty("metric_version").GetInt32().ShouldBe(1);
        active.TryGetProperty("recorded_by", out _).ShouldBeFalse();
        var export = items.Single(item => item.GetProperty("metric").GetString() == "g1_exports");
        export.GetProperty("value").ValueKind.ShouldBe(JsonValueKind.Null);
        export.GetProperty("unavailable_reason").GetString().ShouldBe("export_not_recorded");
    }

    [Fact]
    public async Task LatestReturnsOneRowPerMetric()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        var firstId = Guid.CreateVersion7();
        var secondId = Guid.CreateVersion7();
        var exportId = Guid.CreateVersion7();
        await GateMetricTestSupport.InsertViaDefinerAsync(
            _fixture,
            database,
            GateMetricTestSupport.RowJson(firstId, "g1_active_teams", value: 1m, numerator: 1m),
            GateMetricTestSupport.RowJson(exportId, "g1_exports", value: 5m, numerator: 5m));
        await GateMetricTestSupport.InsertViaDefinerAsync(
            _fixture,
            database,
            GateMetricTestSupport.RowJson(secondId, "g1_active_teams", value: 2m, numerator: 2m));

        using var host = CreateHost(database, OperatorGateMode.Permitted);
        using var client = CreateOperatorClient(host);

        var (status, body) = await GetAsync(client, "/internal/operator/gate-metrics/g1/latest");
        status.ShouldBe(HttpStatusCode.OK);
        using var report = JsonDocument.Parse(body);
        report.RootElement.GetProperty("computed_at").ValueKind.ShouldBe(JsonValueKind.String);
        var metrics = report.RootElement.GetProperty("metrics").EnumerateArray().ToList();
        metrics.Count.ShouldBe(2);
        var active = metrics.Single(item => item.GetProperty("metric").GetString() == "g1_active_teams");
        active.GetProperty("value").GetDecimal().ShouldBe(2m);
        active.GetProperty("numerator").GetDecimal().ShouldBe(2m);
        metrics.Select(item => item.GetProperty("metric").GetString()).ShouldBe(
            ["g1_active_teams", "g1_exports"]);
        var clauses = report.RootElement.GetProperty("clauses").EnumerateArray().ToList();
        clauses.ShouldContain(clause =>
            clause.GetProperty("text").GetString() == GateMetricClauses.G1Go);
    }

    // One factory per case: a derived WithWebHostBuilder host would leave its parent undisposed.
    internal TenancyApiFactory CreateHost(string database, OperatorGateMode gate) =>
        TenancyApiFactory.RealResolver(
            _fixture.AppConnectionString(database),
            UsageReadsWorld.OperatorHost,
            services: services =>
            {
                if (gate == OperatorGateMode.Permitted)
                {
                    services.AddSingleton<IOperatorGate>(new PermitGate());
                }
            });

    internal static HttpClient CreateOperatorClient(TenancyApiFactory host)
    {
        var client = host.CreateClient();
        client.BaseAddress = new Uri(UsageReadsWorld.OperatorOrigin);
        return client;
    }

    internal static async Task<(HttpStatusCode Status, string Body)> GetAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private sealed class PermitGate : IOperatorGate
    {
        public ValueTask<bool> IsOperatorAsync(HttpContext httpContext)
        {
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("D"))],
                authenticationType: "operator-test"));
            return ValueTask.FromResult(true);
        }
    }
}
