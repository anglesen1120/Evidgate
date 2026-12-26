using System.Text.RegularExpressions;
using Evidgate.Api.OperatorIngress;
using Evidgate.Modules.Identity.Operators;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>One discovered operator route: its verb, route template and declared access class.</summary>
internal sealed record OperatorRouteDescription(
    string Method,
    string Template,
    OperatorAccess Access,
    bool AnonymousEntry)
{
    internal string Key => $"{Method} {Template} {Access} {AnonymousEntry}";
}

/// <summary>Discovers the operator endpoints the host maps and describes each one's class.</summary>
internal static class OperatorHttpRoutes
{
    internal static IEnumerable<RouteEndpoint> Discover(OperatorHttpTestHost host) =>
        host.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?
                .TrimStart('/')
                .StartsWith("internal/operator", StringComparison.OrdinalIgnoreCase) == true);

    internal static string MethodOf(RouteEndpoint endpoint)
    {
        var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
        return methods is { Count: > 0 } ? methods[0] : "GET";
    }

    internal static string TemplateOf(RouteEndpoint endpoint) =>
        "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/');

    internal static string PathOf(RouteEndpoint endpoint) =>
        Regex.Replace(TemplateOf(endpoint), @"\{[^}]+\}", Guid.CreateVersion7().ToString("D"));

    internal static OperatorAccess? DeclaredAccess(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<OperatorAccessMetadata>()?.Access;

    internal static bool IsAnonymous(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<OperatorAccessMetadata>()?.AnonymousEntry == true;

    /// <summary>The discovered routes in ordinal order, each with its class, for exact-set comparison.</summary>
    internal static OperatorRouteDescription[] Descriptions(OperatorHttpTestHost host) =>
        [.. Discover(host)
            .Select(endpoint => new OperatorRouteDescription(
                MethodOf(endpoint),
                TemplateOf(endpoint),
                DeclaredAccess(endpoint) ?? throw new InvalidOperationException(
                    $"operator route {TemplateOf(endpoint)} declares no access class"),
                IsAnonymous(endpoint)))
            .OrderBy(route => route.Key, StringComparer.Ordinal)];

    /// <summary>The expected routes of the operator ingress, each with its class and entry flag.</summary>
    internal static OperatorRouteDescription[] Expected() =>
        [.. new OperatorRouteDescription[]
            {
                new("GET", "/internal/operator/auth/start", OperatorAccess.Session, true),
                new("GET", "/internal/operator/auth/callback", OperatorAccess.Session, true),
                new("GET", "/internal/operator/session", OperatorAccess.Session, false),
                new("GET", "/internal/operator/console", OperatorAccess.Session, true),
                new("GET", "/internal/operator/console/{**path}", OperatorAccess.Session, true),
                new("POST", "/internal/operator/support-grants", OperatorAccess.Session, false),
                new("GET", "/internal/operator/support-grants/mine", OperatorAccess.Session, false),
                new("POST", "/internal/operator/support-grants/{id:guid}/relinquish", OperatorAccess.Session, false),
                new("GET", "/internal/operator/orgs/{o:guid}/projects", OperatorAccess.TenantScoped, false),
                new("GET", "/internal/operator/orgs", OperatorAccess.Session, false),
                new("GET", "/internal/operator/orgs/{o:guid}/usage", OperatorAccess.TenantScoped, false),
                new("POST", "/internal/operator/session/sign-out", OperatorAccess.Session, false),
                new("GET", "/internal/operator/tasks/dead-letter", OperatorAccess.TenantScoped, false),
                new("POST", "/internal/operator/tasks/dead-letter/{id:guid}/replay", OperatorAccess.TenantScoped, false),
                new("GET", "/internal/operator/ai", OperatorAccess.Session, false),
                new("PUT", "/internal/operator/ai-spend/global-cap", OperatorAccess.PlatformCommand, false),
                new("POST", "/internal/operator/healing/switch", OperatorAccess.PlatformCommand, false),
                new(
                    "POST",
                    "/internal/operator/orgs/{o:guid}/service-identities/revoke-all",
                    OperatorAccess.PlatformCommand,
                    false),
                new(
                    "POST",
                    "/internal/operator/orgs/{o:guid}/runs/{r:guid}/evaluations",
                    OperatorAccess.PlatformCommand,
                    false),
                new("GET", "/internal/operator/hosted-workers", OperatorAccess.Session, false),
                new("POST", "/internal/operator/hosted-workers", OperatorAccess.PlatformCommand, false),
                new("POST", "/internal/operator/hosted-workers/{id:guid}/revoke", OperatorAccess.PlatformCommand, false),
                new("GET", "/internal/operator/hosted-execution/switch", OperatorAccess.Session, false),
                new("POST", "/internal/operator/hosted-execution/switch", OperatorAccess.PlatformCommand, false),
                new("GET", "/internal/operator/sign-up/switch", OperatorAccess.Session, false),
                new("POST", "/internal/operator/sign-up/switch", OperatorAccess.PlatformCommand, false),
                new("GET", "/internal/operator/settings/{group}", OperatorAccess.Session, false),
                new("GET", "/internal/operator/settings/{group}/history", OperatorAccess.Session, false),
                new("PUT", "/internal/operator/settings/{group}", OperatorAccess.PlatformCommand, false),
                new("POST", "/internal/operator/mail/diagnostics", OperatorAccess.PlatformCommand, false),
                new("GET", "/internal/operator/mail/diagnostics/{id:guid}", OperatorAccess.Session, false),
                new("GET", "/internal/operator/gate-metrics", OperatorAccess.PlatformCommand, false),
                new("GET", "/internal/operator/gate-metrics/{gate}/latest", OperatorAccess.PlatformCommand, false),
                new("GET", "/internal/operator/orgs/{orgId:guid}/usage-ledger", OperatorAccess.TenantScoped, false),
                new("GET", "/internal/operator/orgs/{orgId:guid}/usage-reconciliation", OperatorAccess.TenantScoped, false),
                new("GET", "/internal/operator/orgs/{orgId:guid}/invoice-worksheet", OperatorAccess.Billing, false),
                new("GET", "/internal/operator/orgs/{orgId:guid}/cost", OperatorAccess.TenantScoped, false),
                new("POST", "/internal/operator/billing/orgs/{orgId:guid}/quota-raise", OperatorAccess.Billing, false),
                new("POST", "/internal/operator/billing/orgs/{orgId:guid}/statements", OperatorAccess.Billing, false),
                new("POST", "/internal/operator/webhook-deliveries/{event_id:guid}/replay", OperatorAccess.TenantScoped, false),
                new("GET", "/internal/operator/plans", OperatorAccess.Session, false),
                new("GET", "/internal/operator/plans/{code}", OperatorAccess.Session, false),
                new("PUT", "/internal/operator/plans/{code}", OperatorAccess.PlatformCommand, false),
                new("GET", "/internal/operator/orgs/{o:guid}/plan-assignment", OperatorAccess.Billing, false),
                new("PUT", "/internal/operator/orgs/{o:guid}/plan-assignment", OperatorAccess.Billing, false),
            }
            .OrderBy(route => route.Key, StringComparer.Ordinal)];
}
