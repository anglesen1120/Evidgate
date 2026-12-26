using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Isolation.Tests.Api;

/// <summary>
/// 02.9.1 AC2, pure (no container, no host, no network): the spec inventory reads
/// <c>contracts/openapi.yaml</c> correctly, the served inventory reads endpoint
/// metadata, and the coverage gate goes red for an uncovered, stale or unspecified
/// route and green once the route is covered or allowlisted.
/// </summary>
public sealed class RouteCoverageTests
{
    private static readonly ApiRoute GetOrg = new("GET", "/v1/orgs/{o}");
    private static readonly ApiRoute GetCase = new("GET", "/v1/cases/{c}");
    private static readonly ApiRoute DeleteOrg = new("DELETE", "/v1/orgs/{o}");
    private static readonly ApiRoute LegacyRun = new("POST", "/v1/legacy/run");

    private static readonly IReadOnlyDictionary<ApiRoute, string> NoAllowlist = new Dictionary<ApiRoute, string>();

    [Fact]
    public void Spec_Lists_Known_Operations_Once_Under_V1()
    {
        var routes = OpenApiRouteInventory.Load();

        routes.ShouldContain(new ApiRoute("GET", "/v1/orgs/{o}"));
        routes.ShouldContain(new ApiRoute("PATCH", "/v1/projects/{p}"));
        routes.ShouldContain(new ApiRoute("POST", "/v1/ci/token"));
        routes.ShouldContain(new ApiRoute("DELETE", "/v1/orgs/{o}/memberships/{m}/roles/{r}"));
        routes.Distinct().Count().ShouldBe(routes.Count);
        routes.ShouldAllBe(route => ApiRoute.IsVersioned(route.Template));
    }

    [Fact]
    public void Spec_Parse_Ignores_Siblings_And_Folded_Scalars()
    {
        string[] spec =
        [
            "openapi: 3.1.0",
            "servers:",
            "  - url: /v1",
            "paths:",
            "  /things/{id}:",
            "    summary: Things",
            "    description: >-",
            "      get: this folded text is not an operation",
            "    parameters:",
            "      - $ref: '#/components/parameters/Id'",
            "    get:",
            "      description: >-",
            "        post: nor is this",
            "      responses:",
            "        '200':",
            "          $ref: '#/components/responses/Ok'",
            "    delete:",
            "      responses: {}",
            "components:",
            "  schemas: {}",
        ];

        var routes = OpenApiRouteInventory.Parse(spec, "inline.yaml");

        routes.ShouldBe([new ApiRoute("GET", "/v1/things/{id}"), new ApiRoute("DELETE", "/v1/things/{id}")]);
    }

    [Fact]
    public void Spec_Parse_Fails_Loudly_With_The_Line_Number()
    {
        string[] spec =
        [
            "servers:",
            "  - url: /v1",
            "paths:",
            "  /things:",
            "   get:",
            "      responses: {}",
        ];

        var exception = Should.Throw<InvalidOperationException>(() => OpenApiRouteInventory.Parse(spec, "bad.yaml"));

        exception.Message.ShouldStartWith("bad.yaml:5:");
    }

    [Fact]
    public void Gate_Is_Red_For_An_Uncovered_Route_And_Green_Once_Covered()
    {
        ApiRoute[] routes = [GetOrg, GetCase];

        var red = RouteCoverage.Check(routes, routes, [GetOrg], NoAllowlist);

        red.IsClean.ShouldBeFalse();
        red.Uncovered.ShouldBe([GetCase]);
        red.Describe().ShouldContain("uncovered: GET /v1/cases/{c} — add an isolation case in IsolationRouteCases");
        red.Describe().ShouldNotContain("GET /v1/orgs/{o} —");

        var green = RouteCoverage.Check(routes, routes, [GetOrg, GetCase], NoAllowlist);

        green.IsClean.ShouldBeTrue(green.Describe());
        green.Uncovered.ShouldBeEmpty();
    }

    [Fact]
    public void Gate_Reports_A_Stale_Covered_Route()
    {
        var result = RouteCoverage.Check([GetOrg, DeleteOrg], [GetOrg], [GetOrg, DeleteOrg], NoAllowlist);

        result.IsClean.ShouldBeFalse();
        result.Stale.ShouldBe([DeleteOrg]);
        result.Describe().ShouldContain("stale: DELETE /v1/orgs/{o}");

        // A spec route that is not served yet is informational, never a violation.
        var pending = RouteCoverage.Check([GetOrg, DeleteOrg], [GetOrg], [GetOrg], NoAllowlist);
        pending.IsClean.ShouldBeTrue(pending.Describe());
        pending.Pending.ShouldBe([DeleteOrg]);
    }

    [Fact]
    public void Gate_Reports_A_Served_Route_Missing_From_The_Spec_Unless_Allowlisted()
    {
        ApiRoute[] served = [GetOrg, LegacyRun];

        var red = RouteCoverage.Check([GetOrg], served, served, NoAllowlist);

        red.IsClean.ShouldBeFalse();
        red.Unspecified.ShouldBe([LegacyRun]);
        red.Describe().ShouldContain("unspecified: POST /v1/legacy/run");

        var allowlist = new Dictionary<ApiRoute, string> { [LegacyRun] = "an operational surface outside the V1 contract" };
        var green = RouteCoverage.Check([GetOrg], served, served, allowlist);

        green.IsClean.ShouldBeTrue(green.Describe());
    }

    [Fact]
    public void Route_Constraints_Are_Normalised()
    {
        var route = new ApiRoute("get", "/v1/cases/{id:guid}/");

        route.ShouldBe(new ApiRoute("GET", "/v1/cases/{id}"));
        route.ToString().ShouldBe("GET /v1/cases/{id}");
        new ApiRoute("GET", "/v1//cases/{id?}").ShouldBe(route);
        new ApiRoute("GET", "/v1/cases/{id:guid}").GetHashCode().ShouldBe(route.GetHashCode());
        Should.Throw<ArgumentException>(() => new ApiRoute("GET", "/v10/cases"));
    }

    [Fact]
    public void Served_Inventory_Reads_V1_Route_Endpoints_With_Their_Methods()
    {
        Endpoint[] endpoints =
        [
            Route("/v1/cases/{id:guid}", "GET", "PATCH"),
            Route("/v1/legacy/run"),
            Route("/internal/health/live", "GET"),
            Route("/v10/other", "GET"),
        ];
        using var services = new ServiceCollection()
            .AddSingleton<EndpointDataSource>(new DefaultEndpointDataSource(endpoints))
            .BuildServiceProvider();

        var routes = ServedRouteInventory.From(services);

        routes.ShouldBe(
        [
            new ApiRoute("GET", "/v1/cases/{id}"),
            new ApiRoute("PATCH", "/v1/cases/{id}"),
            new ApiRoute(ServedRouteInventory.AnyMethod, "/v1/legacy/run"),
        ]);
    }

    /// <summary>
    /// The thirty-one authoring operations of 13.1.1 §5 and the pending-changes queue (13.1.1-T2.4, 13.1.1-T3,
    /// 13.1.1-T4, 13.1.1-T5 and 13.1.2), with the permission each documents: reads carry <c>authoring:read</c>,
    /// every write <c>authoring:write</c>.
    /// </summary>
    private static readonly (string Method, string Template, string Permission)[] AuthoringOperations =
    [
        ("GET", "/v1/projects/{p}/authoring/tree", "authoring:read"),
        ("POST", "/v1/projects/{p}/authoring/nodes", "authoring:write"),
        ("PATCH", "/v1/projects/{p}/authoring/nodes/{n}", "authoring:write"),
        ("POST", "/v1/projects/{p}/authoring/nodes/{n}/reorder", "authoring:write"),
        ("DELETE", "/v1/projects/{p}/authoring/nodes/{n}", "authoring:write"),
        ("GET", "/v1/projects/{p}/authoring/checklist-items", "authoring:read"),
        ("POST", "/v1/projects/{p}/authoring/checklist-items", "authoring:write"),
        ("PATCH", "/v1/projects/{p}/authoring/checklist-items/{i}", "authoring:write"),
        ("DELETE", "/v1/projects/{p}/authoring/checklist-items/{i}", "authoring:write"),
        ("GET", "/v1/projects/{p}/authoring/manual-cases", "authoring:read"),
        ("POST", "/v1/projects/{p}/authoring/manual-cases", "authoring:write"),
        ("GET", "/v1/projects/{p}/authoring/manual-cases/{m}", "authoring:read"),
        ("PATCH", "/v1/projects/{p}/authoring/manual-cases/{m}", "authoring:write"),
        ("DELETE", "/v1/projects/{p}/authoring/manual-cases/{m}", "authoring:write"),
        ("POST", "/v1/projects/{p}/authoring/manual-cases/{m}/state", "authoring:write"),
        ("POST", "/v1/projects/{p}/authoring/manual-cases/{m}/item", "authoring:write"),
        ("GET", "/v1/projects/{p}/authoring/requirements", "authoring:read"),
        ("POST", "/v1/projects/{p}/authoring/requirements", "authoring:write"),
        ("GET", "/v1/projects/{p}/authoring/requirements/{r}", "authoring:read"),
        ("PATCH", "/v1/projects/{p}/authoring/requirements/{r}", "authoring:write"),
        ("DELETE", "/v1/projects/{p}/authoring/requirements/{r}", "authoring:write"),
        ("GET", "/v1/projects/{p}/authoring/requirements/{r}/versions", "authoring:read"),
        ("POST", "/v1/projects/{p}/authoring/requirements/{r}/restore", "authoring:write"),
        ("GET", "/v1/projects/{p}/authoring/requirements/{r}/coverage", "authoring:read"),
        ("POST", "/v1/projects/{p}/authoring/requirements/{r}/links", "authoring:write"),
        ("DELETE", "/v1/projects/{p}/authoring/requirements/{r}/links/{l}", "authoring:write"),
        ("POST", "/v1/projects/{p}/authoring/requirements/{r}/links/{l}/relink", "authoring:write"),
        ("POST", "/v1/projects/{p}/authoring/requirements/{r}/links/{l}/dismiss", "authoring:write"),
        ("POST", "/v1/projects/{p}/authoring/reports", "authoring:write"),
        ("GET", "/v1/projects/{p}/authoring/reports", "authoring:read"),
        ("GET", "/v1/projects/{p}/authoring/reports/{r}", "authoring:read"),
        ("GET", "/v1/projects/{p}/authoring/reports/{r}/download", "authoring:read"),
        ("GET", "/v1/projects/{p}/authoring/reports/jobs/{j}", "authoring:read"),
        ("POST", "/v1/projects/{p}/authoring/reports/{r}/shares", "project:write"),
        ("GET", "/v1/projects/{p}/authoring/reports/{r}/shares", "project:write"),
        ("DELETE", "/v1/projects/{p}/authoring/reports/{r}/shares/{s}", "project:write"),
        ("GET", "/v1/shared-report", "none"),
        // 13.1.1-T3: the version timeline (routes 22, 23) and the four restore routes (6, 11, 18, 24).
        ("GET", "/v1/projects/{p}/authoring/versions", "authoring:read"),
        ("GET", "/v1/projects/{p}/authoring/versions/{v}", "authoring:read"),
        ("POST", "/v1/projects/{p}/authoring/nodes/{n}/restore", "authoring:write"),
        ("POST", "/v1/projects/{p}/authoring/checklist-items/{i}/restore", "authoring:write"),
        ("POST", "/v1/projects/{p}/authoring/manual-cases/{m}/restore", "authoring:write"),
        ("POST", "/v1/projects/{p}/authoring/versions/{v}/restore", "authoring:write"),
        // 13.1.1-T5: route 25, the import/export pair (a file in, a file out; the same permission split as the rest).
        ("POST", "/v1/projects/{p}/authoring/import", "authoring:write"),
        ("GET", "/v1/projects/{p}/authoring/export", "authoring:read"),
        // 13.1.1-T4: routes 20 and 21, the manual-case link pair.
        ("POST", "/v1/projects/{p}/authoring/manual-cases/{m}/links", "authoring:write"),
        ("DELETE", "/v1/projects/{p}/authoring/manual-cases/{m}/links/{c}", "authoring:write"),
        // The pending-changes queue: the page and one change as reads, and queueing, discarding and the
        // batched apply as writes — the apply route's custom-method spelling carries the colon inside
        // its last segment, so it is also the fixture the inventory's path-key reader must accept.
        ("GET", "/v1/projects/{p}/authoring/changes", "authoring:read"),
        ("POST", "/v1/projects/{p}/authoring/changes", "authoring:write"),
        ("GET", "/v1/projects/{p}/authoring/changes/{c}", "authoring:read"),
        ("POST", "/v1/projects/{p}/authoring/changes/{c}/discard", "authoring:write"),
        ("POST", "/v1/projects/{p}/authoring/changes:apply", "authoring:write"),
        // The requirement intake pair: the record route is the generation gate, the read the authoring read.
        ("POST", "/v1/projects/{p}/authoring/intakes", "authoring:generate"),
        ("GET", "/v1/projects/{p}/authoring/intakes/{i}", "authoring:read"),
        ("POST", "/v1/projects/{p}/authoring/intakes/{i}/spec-section", "authoring:write"),
        // The requirement-attachment routes: the policy, upload and complete routes are the generation gate (the
        // policy read included), and the input read is the authoring read.
        ("GET", "/v1/projects/{p}/authoring/inputs/upload-policy", "authoring:generate"),
        ("POST", "/v1/projects/{p}/authoring/inputs/upload-url", "authoring:generate"),
        ("POST", "/v1/projects/{p}/authoring/inputs/{a}/complete", "authoring:generate"),
        ("GET", "/v1/projects/{p}/authoring/inputs/{a}", "authoring:read"),
        // The generation routes: create and cancel are the generation gate, the reads the authoring read and accept
        // publishes drafts under the authoring write.
        ("POST", "/v1/projects/{p}/authoring/generations", "authoring:generate"),
        ("GET", "/v1/projects/{p}/authoring/generations", "authoring:read"),
        ("GET", "/v1/projects/{p}/authoring/generations/{g}", "authoring:read"),
        ("POST", "/v1/projects/{p}/authoring/generations/{g}/cancel", "authoring:generate"),
        ("POST", "/v1/projects/{p}/authoring/generations/{g}/accept", "authoring:write"),
        // Manual runs: the writes are manual_run:write, the reads authoring:read.
        ("POST", "/v1/projects/{p}/manual-runs", "manual_run:write"),
        ("GET", "/v1/projects/{p}/manual-runs", "authoring:read"),
        ("GET", "/v1/manual-runs/{r}", "authoring:read"),
        ("POST", "/v1/manual-runs/{r}/results", "manual_run:write"),
        ("POST", "/v1/manual-runs/{r}/release", "manual_run:write"),
        ("POST", "/v1/manual-runs/{r}/close", "manual_run:write"),
        ("POST", "/v1/manual-runs/{r}/cases/{c}/files/upload-url", "manual_run:write"),
        ("POST", "/v1/manual-runs/{r}/cases/{c}/files/{a}/complete", "manual_run:write"),
        ("GET", "/v1/manual-runs/{r}/summary", "authoring:read"),
        // The page files of a generated script: storing one is the generation gate, the list the authoring read.
        ("POST", "/v1/projects/{p}/generated-scripts/{s}/artifacts/upload-url", "script:generate"),
        ("POST", "/v1/projects/{p}/generated-scripts/{s}/artifacts/{a}/complete", "script:generate"),
        ("GET", "/v1/projects/{p}/generated-scripts/{s}/artifacts", "authoring:read"),
        // Filing a bug: the write consent is the connection admin's, filing its own code.
        ("POST", "/v1/projects/{p}/tracker-connections/{c}/write-consent", "project:write"),
        ("DELETE", "/v1/projects/{p}/tracker-connections/{c}/write-consent", "project:write"),
        ("POST", "/v1/projects/{p}/tracker/issues/preview", "tracker:create_issue"),
        ("POST", "/v1/projects/{p}/tracker/issues", "tracker:create_issue"),
        ("GET", "/v1/projects/{p}/tracker/issues/{operationId}", "tracker:create_issue"),
    ];

    /// <summary>
    /// 13.1.1-T2.4: every operation of <c>contracts/openapi.yaml</c> declares the <c>x-permission</c> that gates it, and
    /// the thirty-one authoring operations of §5 and the changes queue are in the inventory with the permission
    /// they assign — so an authoring route can never ship without its gate, and a spec addition cannot slip in
    /// without one.
    /// </summary>
    [Fact]
    public void EveryOperationDeclaresXPermission()
    {
        var operations = OpenApiRouteInventory.Permissions();

        // Non-vacuity: the permission reader sees exactly the operations the coverage gate sees, in the same order.
        operations.Select(operation => operation.Route).ToList().ShouldBe(OpenApiRouteInventory.Load().ToList());

        OpenApiRouteInventory.EveryOperationDeclaresXPermission(operations).ShouldBeEmpty(
            "every spec operation must declare x-permission (13.1.1-T2.4)");

        foreach (var (method, template, permission) in AuthoringOperations)
        {
            var route = new ApiRoute(method, template);
            var operation = operations.SingleOrDefault(candidate => candidate.Route == route);

            operation.ShouldNotBeNull($"{route} must be in the contract's operation inventory");
            operation!.Permission.ShouldBe(permission, $"{route} must declare x-permission {permission}");
        }
    }

    /// <summary>The rule is non-vacuous: an operation without <c>x-permission</c> is reported, and a folded scalar's body is not a declaration.</summary>
    [Fact]
    public void EveryOperationDeclaresXPermission_Reports_TheOperationWithoutOne()
    {
        string[] spec =
        [
            "servers:",
            "  - url: /v1",
            "paths:",
            "  /things:",
            "    get:",
            "      operationId: listThings",
            "      x-permission: thing:read",
            "      responses: {}",
            "    post:",
            "      operationId: createThing",
            "      description: >-",
            "        x-permission: not-a-declaration-of-this-operation",
            "      responses: {}",
        ];

        var operations = OpenApiRouteInventory.Permissions(spec, "inline.yaml");
        (string Route, string? Permission)[] expected =
        [
            ("GET /v1/things", "thing:read"),
            ("POST /v1/things", null),
        ];

        operations.Select(operation => (operation.Route.ToString(), operation.Permission)).ToList().ShouldBe(expected);

        var violations = OpenApiRouteInventory.EveryOperationDeclaresXPermission(operations);
        string[] expectedViolation = ["POST /v1/things declares no x-permission"];

        violations.ShouldBe(expectedViolation);
    }

    private static RouteEndpoint Route(string pattern, params string[] methods)
    {
        var metadata = methods.Length == 0
            ? EndpointMetadataCollection.Empty
            : new EndpointMetadataCollection(new HttpMethodMetadata(methods));

        return new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(pattern), 0, metadata, pattern);
    }
}
