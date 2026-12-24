using System.Net;
using Evidgate.Api.OperatorIngress;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The operator routes that touch one tenant's data: each is either opened by a support grant and wired to the grant
/// filter, or stays refused and is named here. A new tenant-scoped route that is neither turns this class red.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OperatorHttpGrantGuardTests(DatabaseFixture fixture)
{
    /// <summary>Tenant-scoped operator routes that no support grant opens; the gate refuses every one of them.</summary>
    private static readonly string[] PinnedDenied =
    [
        "GET /internal/operator/orgs/{orgId:guid}/cost",
        "GET /internal/operator/orgs/{orgId:guid}/usage-ledger",
        "GET /internal/operator/orgs/{orgId:guid}/usage-reconciliation",
        "GET /internal/operator/tasks/dead-letter",
        "POST /internal/operator/tasks/dead-letter/{id:guid}/replay",
        "POST /internal/operator/webhook-deliveries/{event_id:guid}/replay",
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void EveryTenantScopedRoute_IsGrantGuardedOrPinnedDenied()
    {
        using var host = new OperatorHttpTestHost(fixture);
        var denied = new HashSet<string>(PinnedDenied, StringComparer.Ordinal);
        var seenDenied = new List<string>();
        var guarded = 0;

        foreach (var endpoint in OperatorHttpRoutes.Discover(host)
            .Where(route => OperatorHttpRoutes.DeclaredAccess(route) == OperatorAccess.TenantScoped))
        {
            var key = $"{OperatorHttpRoutes.MethodOf(endpoint)} {OperatorHttpRoutes.TemplateOf(endpoint)}";
            var metadata = endpoint.Metadata.GetMetadata<OperatorAccessMetadata>()!;
            var declaresGrant = metadata.Permission is not null || metadata.ObjectType is not null;

            if (denied.Contains(key))
            {
                declaresGrant.ShouldBeFalse($"{key} is pinned as denied, so it must not declare a grant permission");
                seenDenied.Add(key);
                continue;
            }

            // Not pinned: it must be a fully wired grant route, otherwise the route is unguarded.
            metadata.Permission.ShouldNotBeNullOrWhiteSpace($"{key} is tenant-scoped, unpinned and declares no permission");
            metadata.ObjectType.ShouldNotBeNullOrWhiteSpace($"{key} declares a permission but no object type");
            OperatorHttpRoutes.MethodOf(endpoint).ShouldBe("GET", $"{key}: a grant opens reads only");
            endpoint.RoutePattern.Parameters
                .Select(parameter => parameter.Name)
                .ShouldContain("o", $"{key} must name the organization as {{o}}");
            guarded++;
        }

        seenDenied.Order(StringComparer.Ordinal).ShouldBe(
            PinnedDenied.Order(StringComparer.Ordinal), "a pinned denied route no longer exists or changed class");
        guarded.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void RoutesDeclaringAGrantPermission_AreExactlyTheProjectList()
    {
        using var host = new OperatorHttpTestHost(fixture);

        var declared = OperatorHttpRoutes.Discover(host)
            .Select(endpoint => (endpoint, metadata: endpoint.Metadata.GetMetadata<OperatorAccessMetadata>()!))
            .Where(item => item.metadata.Permission is not null || item.metadata.ObjectType is not null)
            .Select(item => $"{OperatorHttpRoutes.MethodOf(item.endpoint)} {OperatorHttpRoutes.TemplateOf(item.endpoint)} "
                + $"{item.metadata.Permission} {item.metadata.ObjectType}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        // The billing routes name no object: the database checks the grant for the organization in the call.
        declared.ShouldBe(
        [
            "GET /internal/operator/orgs/{o:guid}/plan-assignment billing:write ",
            "GET /internal/operator/orgs/{o:guid}/projects project:read organization",
            "GET /internal/operator/orgs/{o:guid}/usage usage:read usage_summary",
            "PUT /internal/operator/orgs/{o:guid}/plan-assignment billing:write ",
        ]);
    }

    [Fact]
    public async Task EveryGrantRoute_RunsTheGrantFilter_AnOperatorWithoutAGrantIsRefusedByIt()
    {
        using var host = CreateHost(fixture);
        var (client, signed) = await SignInOperatorAsync(host);
        var opensBefore = host.TenantScopes.Opens;
        var checkedRoutes = 0;

        foreach (var endpoint in OperatorHttpRoutes.Discover(host)
            .Where(route => route.Metadata.GetMetadata<OperatorAccessMetadata>() is { Permission: not null }))
        {
            var key = $"{OperatorHttpRoutes.MethodOf(endpoint)} {OperatorHttpRoutes.TemplateOf(endpoint)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, OperatorHttpRoutes.PathOf(endpoint));
            request.Headers.Add("Cookie", signed.CookieHeader);
            using var response = await client.SendAsync(request, Token);

            // Only the filter answers no_support_grant; a route that skipped it would reach its handler instead.
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, key);
            (await ErrorCodeAsync(response)).ShouldBe("no_support_grant", key);
            checkedRoutes++;
        }

        checkedRoutes.ShouldBeGreaterThan(0);
        host.TenantScopes.Opens.ShouldBe(opensBefore, "a request refused by the grant filter opens no tenant transaction");
    }
}
