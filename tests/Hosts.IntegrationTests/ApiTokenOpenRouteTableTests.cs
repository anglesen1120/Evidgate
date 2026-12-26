using System.Text;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.Modules.Identity.Tokens;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// Pins the served /v1 routes an API token may read, computed through <see cref="ApiTokenRouteRules.Refuse"/>.
/// </summary>
public sealed class ApiTokenOpenRouteTableTests
{
    private const string DeadConnectionString =
        "Host=127.0.0.1;Port=1;Username=evidgate_app;Database=evidgate;Timeout=2";

    private const string TransportProbeRoute = "/v1/test/transport";

    private static readonly string[] PinnedAllowedMarks =
    [
        "GET /v1/artifacts/{a}",
        "GET /v1/artifacts/{a}/download-url",
        "GET /v1/environment-revisions/{id}",
        "GET /v1/releases/{id}",
        "GET /v1/releases/{id}/decision",
        "GET /v1/runs/{r}",
        "GET /v1/runs/{r}/artifacts",
        "GET /v1/runs/{r}/attempts",
        "GET /v1/runs/{r}/decision",
        "GET /v1/runs/{r}/reports",
        "GET /v1/runs/{r}/reports/{report_id}/comparison",
        "GET /v1/runs/{run_id}/evidence-revisions",
    ];

    private static readonly string[] PinnedWriteOpenRoutes =
    [
        "POST /v1/projects/{p}/generated-scripts",
        "POST /v1/projects/{p}/generated-scripts/context",
        "POST /v1/projects/{p}/generated-scripts/{s}/artifacts/upload-url",
        "POST /v1/projects/{p}/generated-scripts/{s}/artifacts/{a}/complete",
    ];

    private static readonly string[] PinnedDeniedMarks =
    [
        "GET /v1/projects/{p}/authoring/generations/{g}",
        "GET /v1/projects/{p}/authoring/intakes/{i}",
        "GET /v1/projects/{p}/generated-scripts/{s}/content",
        "GET /v1/healing/candidates/{c}",
        "GET /v1/projects/{p}/healing/candidates",
        "GET /v1/projects/{p}/hosted-origins",
        "GET /v1/projects/{p}/testability",
        "GET /v1/projects/{p}/tracker/issues/{operationId}",
    ];

    /// <summary>Every served <c>/v1</c> route a verified token may read with its own org/project.</summary>
    private static readonly string[] PinnedOpenRoutes =
    [
        .. PinnedAllowedMarks,
        "GET /v1/projects/{p}",
        "GET /v1/projects/{p}/ai-settings",
        "GET /v1/projects/{p}/ai-settings/templates",
        "GET /v1/projects/{p}/ai-settings/versions",
        "GET /v1/projects/{p}/ai-settings/versions/{version_no}",
        "GET /v1/projects/{p}/api-tokens",
        "GET /v1/projects/{p}/artifact-kind-policy",
        "GET /v1/projects/{p}/authoring/changes",
        "GET /v1/projects/{p}/authoring/changes/{c}",
        "GET /v1/projects/{p}/authoring/checklist-items",
        "GET /v1/projects/{p}/authoring/export",
        "GET /v1/projects/{p}/authoring/generations",
        "GET /v1/projects/{p}/authoring/inputs/upload-policy",
        "GET /v1/projects/{p}/authoring/inputs/{a}",
        "GET /v1/projects/{p}/authoring/manual-cases",
        "GET /v1/projects/{p}/authoring/manual-cases/{m}",
        "GET /v1/projects/{p}/authoring/reports",
        "GET /v1/projects/{p}/authoring/reports/jobs/{j}",
        "GET /v1/projects/{p}/authoring/reports/{r}",
        "GET /v1/projects/{p}/authoring/reports/{r}/download",
        "GET /v1/projects/{p}/authoring/reports/{r}/shares",
        "GET /v1/projects/{p}/authoring/requirements",
        "GET /v1/projects/{p}/authoring/requirements/{r}",
        "GET /v1/projects/{p}/authoring/requirements/{r}/coverage",
        "GET /v1/projects/{p}/authoring/requirements/{r}/versions",
        "GET /v1/projects/{p}/authoring/tree",
        "GET /v1/projects/{p}/authoring/versions",
        "GET /v1/projects/{p}/authoring/versions/{v}",
        "GET /v1/projects/{p}/case-import-mappings",
        "GET /v1/projects/{p}/cases",
        "GET /v1/projects/{p}/deploy-targets",
        "GET /v1/projects/{p}/deploy-targets/{t}",
        "GET /v1/projects/{p}/generated-scripts",
        "GET /v1/projects/{p}/generated-scripts/{s}",
        "GET /v1/projects/{p}/generated-scripts/{s}/artifacts",
        "GET /v1/projects/{p}/generated-scripts/{s}/revision",
        "GET /v1/projects/{p}/drafts",
        "GET /v1/projects/{p}/fixtures",
        "GET /v1/projects/{p}/incidents",
        "GET /v1/projects/{p}/ingest-tokens",
        "GET /v1/projects/{p}/manual-runs",
        "GET /v1/projects/{p}/policies/head",
        "GET /v1/projects/{p}/policy-activation",
        "GET /v1/projects/{p}/quarantine",
        "GET /v1/projects/{p}/releases",
        "GET /v1/projects/{p}/retention",
        "GET /v1/projects/{p}/role-profiles",
        "GET /v1/projects/{p}/role-profiles/{id}",
        "GET /v1/projects/{p}/role-profiles/{id}/versions",
        "GET /v1/projects/{p}/runs",
        "GET /v1/projects/{p}/runs/decision-counts",
        "GET /v1/projects/{p}/suites",
        "GET /v1/projects/{p}/tracker-bugs",
        "GET /v1/projects/{p}/tracker-connections",
        "GET /v1/projects/{p}/tracker-connections/{c}/resources",
        "GET /v1/projects/{p}/tracker-connections/{c}/sync",
        "GET /v1/projects/{p}/tracker-item-links",
        "GET /v1/projects/{p}/waivers",
        "GET /v1/projects/{p}/webhook-deliveries",
        "GET /v1/projects/{p}/webhook-endpoints",
        "GET /v1/projects/{p}/webhook-endpoints/{e}",
        .. PinnedWriteOpenRoutes,
    ];

    [Fact]
    public async Task ServedRoutes_OpenSet_AndMarks_ArePinned()
    {
        await using var host = await IngressKestrelHost.StartAsync(DeadConnectionString);
        var routes = ServedEndpoints(host.GetRequiredService<EndpointDataSource>());

        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();

        AssertOpenRoutes(routes, org, project);
        AssertMarks(routes);
    }

    private static void AssertOpenRoutes(IReadOnlyList<ServedEndpoint> routes, Guid org, Guid project)
    {
        var actual = new List<string>();
        foreach (var route in routes)
        {
            var pattern = route.Endpoint.RoutePattern;
            var mark = route.Endpoint.Metadata.GetMetadata<ApiTokenRouteMetadata>();
            var hasOrg = pattern.Parameters.Any(parameter => string.Equals(parameter.Name, "o", StringComparison.OrdinalIgnoreCase));
            var hasProject = pattern.Parameters.Any(parameter => string.Equals(parameter.Name, "p", StringComparison.OrdinalIgnoreCase));
            var requestRoute = new ApiTokenRoute(
                IsRead: HttpMethods.IsGet(route.Method) || HttpMethods.IsHead(route.Method),
                Mark: mark?.Open,
                OrgSegment: hasOrg ? org.ToString("D") : null,
                ProjectSegment: hasProject ? project.ToString("D") : null,
                WriteMarked: route.Endpoint.Metadata.GetMetadata<ApiTokenWriteMetadata>() is not null);

            if (ApiTokenRouteRules.Refuse(requestRoute, org, project, routeProjectVisible: true) is null)
            {
                actual.Add($"{route.Method} {route.Template}");
            }
        }

        var expected = PinnedOpenRoutes.OrderBy(value => value, StringComparer.Ordinal).ToList();
        var observed = actual.OrderBy(value => value, StringComparer.Ordinal).ToList();
        expected.Count.ShouldBe(77);

        var added = observed.Except(expected, StringComparer.Ordinal).ToList();
        var removed = expected.Except(observed, StringComparer.Ordinal).ToList();
        (added.Count == 0 && removed.Count == 0).ShouldBeTrue(
            "the open API-token routes changed. Review each route, then add it to PinnedOpenRoutes or mark it DenyApiToken, "
            + $"and remove stale pins.\nnewly open: [{string.Join(", ", added)}]\nno longer open: [{string.Join(", ", removed)}]");
        observed.ShouldBe(expected);

        // A third write route open to a token needs a review, not just a mark on the route.
        var writeOpen = routes
            .Where(route => route.Endpoint.Metadata.GetMetadata<ApiTokenWriteMetadata>() is not null)
            .Select(route => $"{route.Method} {route.Template}")
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToList();
        writeOpen.ShouldBe(PinnedWriteOpenRoutes.OrderBy(value => value, StringComparer.Ordinal));
        writeOpen.ShouldAllBe(route => !route.StartsWith("GET ", StringComparison.Ordinal) && !route.StartsWith("HEAD ", StringComparison.Ordinal));
    }

    private static void AssertMarks(IReadOnlyList<ServedEndpoint> routes)
    {
        var allowed = new List<string>();
        var denied = new List<string>();
        foreach (var route in routes)
        {
            var mark = route.Endpoint.Metadata.GetMetadata<ApiTokenRouteMetadata>();
            if (mark is null)
            {
                continue;
            }

            var routeName = $"{route.Method} {route.Template}";
            if (mark.Open)
            {
                allowed.Add(routeName);
            }
            else
            {
                denied.Add(routeName);
            }
        }

        allowed.OrderBy(value => value, StringComparer.Ordinal).ShouldBe(
            PinnedAllowedMarks.OrderBy(value => value, StringComparer.Ordinal));
        denied.OrderBy(value => value, StringComparer.Ordinal).ShouldBe(
            PinnedDeniedMarks.OrderBy(value => value, StringComparer.Ordinal));
        allowed.ShouldAllBe(route => route.StartsWith("GET ", StringComparison.Ordinal));
    }

    private static List<ServedEndpoint> ServedEndpoints(EndpointDataSource source)
    {
        var routes = new List<ServedEndpoint>();
        foreach (var endpoint in source.Endpoints.OfType<RouteEndpoint>())
        {
            var template = NormaliseTemplate(PatternText(endpoint));
            if (!(template == "/v1" || template.StartsWith("/v1/", StringComparison.Ordinal))
                || template == TransportProbeRoute)
            {
                continue;
            }

            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
            if (methods is not { Count: > 0 })
            {
                continue;
            }

            foreach (var method in methods)
            {
                routes.Add(new ServedEndpoint(endpoint, method.ToUpperInvariant(), template));
            }
        }

        routes.Count.ShouldBeGreaterThan(100, "the host must serve the /v1 route table");
        return routes;
    }

    private static string PatternText(RouteEndpoint endpoint)
    {
        var pattern = endpoint.RoutePattern;
        if (!string.IsNullOrWhiteSpace(pattern.RawText))
        {
            return pattern.RawText;
        }

        var text = new StringBuilder();
        foreach (var segment in pattern.PathSegments)
        {
            text.Append('/');
            foreach (var part in segment.Parts)
            {
                switch (part)
                {
                    case RoutePatternLiteralPart literal:
                        text.Append(literal.Content);
                        break;
                    case RoutePatternSeparatorPart separator:
                        text.Append(separator.Content);
                        break;
                    case RoutePatternParameterPart parameter:
                        text.Append('{').Append(parameter.IsCatchAll ? "*" : string.Empty).Append(parameter.Name).Append('}');
                        break;
                    default:
                        throw new InvalidOperationException($"unknown route pattern part '{part.GetType().Name}'");
                }
            }
        }

        return text.Length == 0 ? "/" : text.ToString();
    }

    private static string NormaliseTemplate(string template)
    {
        var text = template.Trim();
        var result = new StringBuilder(text.Length + 1);
        result.Append('/');

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '{')
            {
                var close = text.IndexOf('}', i);
                if (close < 0)
                {
                    throw new ArgumentException($"unbalanced '{{' in route template '{template}'", nameof(template));
                }

                var content = text[(i + 1)..close];
                var nameEnd = content.IndexOfAny([':', '=', '?']);
                var name = nameEnd < 0 ? content : content[..nameEnd];
                if (name.Length == 0)
                {
                    throw new ArgumentException($"empty parameter in route template '{template}'", nameof(template));
                }

                result.Append('{').Append(name).Append('}');
                i = close;
            }
            else if (c == '/')
            {
                if (result[^1] != '/')
                {
                    result.Append('/');
                }
            }
            else
            {
                result.Append(c);
            }
        }

        if (result.Length > 1 && result[^1] == '/')
        {
            result.Length--;
        }

        return result.ToString();
    }

    private sealed record ServedEndpoint(RouteEndpoint Endpoint, string Method, string Template);
}
