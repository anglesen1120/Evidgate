using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Evidgate.Modules.Identity.Options;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// AC4: every route that can be reached without a credential is either anonymous and covered by a named limiter,
/// or refused for malformed input before authentication. The endpoint table of the real Api is walked with no
/// credential, every non-401 answer must match the table in both directions, and each anonymous row is then shown
/// to answer 429 under a tiny budget of the limiter the table names. Operator routes have their own access-class
/// checks in the identity suite; health, metrics and the operator routes are walked by their own rules.
/// </summary>
[Trait("Category", "Docker")]
public sealed class IngressAnonymousRouteTests(PostgresFixture postgres)
{
    private const string TransportProbeRoute = "/v1/test/transport";

    private const string AnonymousBudget = "in-process anonymous budget";

    private const string PostgresLogin = "postgres:login";

    private const string PostgresInvite = "postgres:invite";

    private const string PostgresLink = "postgres:link";

    private const string PostgresCiExchange = "postgres:ci_exchange";

    private const string PostgresReportShare = "postgres:report_share";

    private const string PostgresMagicLinkRequest = "postgres:magic_link_request";

    private const string PostgresMagicLinkVerify = "postgres:magic_link_verify";

    private const string PreAuthInputRefusal =
        "pre-auth input refusal (body/header/idempotency validation before authentication; a valid request answers 401)";

    private static readonly AnonymousRow[] AnonymousRoutes =
    [
        new("GET", "/openapi/{documentName}.json", AnonymousBudget),
        new("GET", "/v1/auth/providers", PostgresLogin),
        new("GET", "/v1/auth/oidc/{provider}/start", PostgresLogin),
        new("GET", "/v1/auth/oidc/{provider}/callback", PostgresLogin),
        new("POST", "/v1/auth/invite-token", PostgresInvite),
        new("POST", "/v1/auth/sign-up", PostgresLogin),
        new("POST", "/v1/auth/magic-link/request", PostgresMagicLinkRequest),
        new("POST", "/v1/auth/magic-link/verify", PostgresMagicLinkVerify),
        new("POST", "/v1/auth/link/{provider}", PostgresLink),
        new("POST", "/v1/ci/token", PostgresCiExchange),
        new("POST", "/v1/agents/token", PostgresCiExchange),
        new("POST", "/v1/hosted-workers/token", PostgresCiExchange),
        new("GET", "/v1/shared-report", PostgresReportShare),
        new("POST", "/v1/webhooks/email-provider", AnonymousBudget),
    ];

    private static readonly PreAuthRow[] PreAuthRoutes =
    [
        new("PATCH", "/v1/cases/{c}"),
        new("PUT", "/v1/healing/switch"),
        new("PATCH", "/v1/orgs/{o}"),
        new("POST", "/v1/orgs/{o}/healing/optin-requests"),
        new("POST", "/v1/orgs/{o}/healing/optin-requests/{id}/approve"),
        new("POST", "/v1/orgs/{o}/healing/optin-requests/{id}/reject"),
        new("POST", "/v1/orgs/{o}/healing/optin-requests/{id}/revoke"),
        new("POST", "/v1/orgs/{o}/memberships"),
        new("PATCH", "/v1/orgs/{o}/memberships/{m}"),
        new("POST", "/v1/orgs/{o}/memberships/{m}/roles"),
        new("POST", "/v1/orgs/{o}/projects"),
        new("POST", "/v1/orgs/{o}/service-identities"),
        new("PATCH", "/v1/projects/{p}"),
        new("POST", "/v1/projects/{p}/api-tokens"),
        new("PUT", "/v1/projects/{p:guid}/artifact-kind-policy/{kind}"),
        new("DELETE", "/v1/projects/{p}/deploy-targets/{t}"),
        new("PATCH", "/v1/projects/{p}/deploy-targets/{t}"),
        new("POST", "/v1/projects/{p}/ingest-tokens"),
        new("PUT", "/v1/projects/{p}/retention"),
        new("POST", "/v1/projects/{p}/suites"),
        new("POST", "/v1/roles"),
        new("PATCH", "/v1/roles/{r}"),
        new("GET", "/v1/suite-revisions/{r}/diff"),
    ];

    [Fact]
    public async Task Every_Route_Without_A_Credential_Is_Classified_And_Covered()
    {
        await using var database = await postgres.CreateMigratedDatabaseAsync();
        await using var host = await IngressKestrelHost.StartAsync(database, configureServices: ConfigureCi);
        using var client = host.CreateClient();

        var anonymousKeys = AnonymousRoutes.Select(row => (row.Method, row.Template)).ToHashSet();
        var preAuthKeys = PreAuthRoutes.Select(row => (row.Method, row.Template)).ToHashSet();
        var discovered = new HashSet<(string Method, string Template)>();
        var observed = new Dictionary<(string Method, string Template), int>();
        foreach (var endpoint in host.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var template = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/');
            if (Skipped(template))
            {
                continue;
            }

            var declared = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
            var methods = declared is { Count: > 0 } ? declared : ["GET"];
            foreach (var method in methods)
            {
                var key = (method, template);
                discovered.Add(key);
                using var response = await SendAsync(client, method, ProbePath(template));
                if (await NeedsCallerAsync(response) && !MachineExchanges.Contains(key))
                {
                    continue;
                }

                observed[key] = (int)response.StatusCode;
            }
        }

        var offenders = observed
            .Where(pair => !anonymousKeys.Contains(pair.Key) && !preAuthKeys.Contains(pair.Key))
            .Select(pair => $"{pair.Key.Method} {pair.Key.Template} => {pair.Value}")
            .ToArray();
        Assert.True(
            offenders.Length == 0,
            "routes that answer without a credential and are in neither table:\n" + string.Join('\n', offenders));

        var stale = anonymousKeys.Concat(preAuthKeys)
            .Where(key => !observed.ContainsKey(key))
            .Select(key => $"{key.Method} {key.Template}")
            .ToArray();
        Assert.True(
            stale.Length == 0,
            "table rows that no longer answer without a credential (or no longer exist):\n" + string.Join('\n', stale));

        Assert.Empty(anonymousKeys.Intersect(preAuthKeys));

        foreach (var row in PreAuthRoutes)
        {
            var status = observed[(row.Method, row.Template)];
            Assert.True(
                status is 400 or 422,
                $"{row.Method} {row.Template} is listed as {PreAuthInputRefusal}, but answered {status}");
        }

        foreach (var row in AnonymousRoutes)
        {
            Assert.NotNull(row.Limiter);
            Assert.Contains((row.Method, row.Template), discovered);
            Assert.True(observed.ContainsKey((row.Method, row.Template)), $"{row.Method} {row.Template} must answer without a credential");
        }
    }

    [Fact]
    public async Task Every_Anonymous_Route_Answers_429_Under_A_Tiny_Budget_Of_Its_Limiter()
    {
        await using var database = await postgres.CreateMigratedDatabaseAsync();
        foreach (var group in AnonymousRoutes.GroupBy(row => row.Limiter))
        {
            await using var host = await IngressKestrelHost.StartAsync(
                database,
                settings: BudgetSettings(group.Key),
                configureServices: group.Key == PostgresCiExchange ? ConfigureCi : null);
            using var client = host.CreateClient();

            foreach (var row in group)
            {
                var path = ProbePath(row.Template);
                var refused = false;
                for (var attempt = 1; attempt <= 5 && !refused; attempt++)
                {
                    using var response = await SendAsync(client, row.Method, path);
                    Assert.False(
                        await NeedsCallerAsync(response) && !MachineExchanges.Contains((row.Method, row.Template)),
                        $"{row.Method} {row.Template} asks for a caller");
                    if ((int)response.StatusCode != 429)
                    {
                        continue;
                    }

                    await IngressAssertions.AssertEnvelopeAsync(
                        response, 429, IngressAssertions.RateLimited, "127.0.0.1", "::1");
                    IngressAssertions.RetryAfter(response);
                    refused = true;
                }

                Assert.True(refused, $"{row.Method} {row.Template} must answer 429 under a tiny {row.Limiter} budget");
            }
        }
    }

    // The machine exchanges refuse every bad credential, an empty one too, as 401 unauthenticated.
    private static readonly (string Method, string Template)[] MachineExchanges =
        [("POST", "/v1/agents/token"), ("POST", "/v1/hosted-workers/token")];

    // A credential exchange also answers 401 to an empty request, with its own code.
    private static async Task<bool> NeedsCallerAsync(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.Unauthorized
        && (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .Contains("\"code\":\"unauthenticated\"", StringComparison.Ordinal);

    private static bool Skipped(string template) =>
        template.StartsWith("/internal/", StringComparison.OrdinalIgnoreCase)
        || template.Equals("/metrics", StringComparison.OrdinalIgnoreCase)
        || template.StartsWith("/metrics/", StringComparison.OrdinalIgnoreCase)
        || template == TransportProbeRoute;

    private static string ProbePath(string template) =>
        Regex.Replace(
            template,
            @"\{([^}:?]+)(?::([^}]+))?\??\}",
            match =>
            {
                var name = match.Groups[1].Value;
                var constraint = match.Groups[2].Value;
                if (string.Equals(name, "documentName", StringComparison.Ordinal))
                {
                    return "v1";
                }

                return constraint.Contains("int", StringComparison.Ordinal) || constraint.Contains("long", StringComparison.Ordinal)
                    ? "1"
                    : Guid.NewGuid().ToString("D");
            });

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT" or "PATCH")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static Dictionary<string, string?> BudgetSettings(string limiter) => limiter switch
    {
        AnonymousBudget => Settings(
            ("EVIDGATE:Api:Ingress:AnonymousPermits", "1"),
            ("EVIDGATE:Api:Ingress:AddressWindowSeconds", "60")),
        PostgresLogin => Settings(
            ("EVIDGATE:Identity:RateLimits:LoginLimit", "1"),
            ("EVIDGATE:Identity:RateLimits:LoginWindowSeconds", "3600"),
            ("EVIDGATE:Identity:RateLimits:LoginMaxKeys", "50000")),
        PostgresInvite => Settings(
            ("EVIDGATE:Identity:RateLimits:InviteLimit", "1"),
            ("EVIDGATE:Identity:RateLimits:InviteWindowSeconds", "3600"),
            ("EVIDGATE:Identity:RateLimits:InviteMaxKeys", "50000")),
        PostgresLink => Settings(
            ("EVIDGATE:Identity:RateLimits:LinkLimit", "1"),
            ("EVIDGATE:Identity:RateLimits:LinkWindowSeconds", "3600"),
            ("EVIDGATE:Identity:RateLimits:LinkMaxKeys", "50000")),
        PostgresCiExchange => Settings(
            ("EVIDGATE:Identity:RateLimits:CiExchangeLimit", "1"),
            ("EVIDGATE:Identity:RateLimits:CiExchangeWindowSeconds", "3600"),
            ("EVIDGATE:Identity:RateLimits:CiExchangeMaxKeys", "50000")),
        PostgresReportShare => Settings(
            ("EVIDGATE:Identity:RateLimits:ReportShareLimit", "1"),
            ("EVIDGATE:Identity:RateLimits:ReportShareWindowSeconds", "3600"),
            ("EVIDGATE:Identity:RateLimits:ReportShareMaxKeys", "50000")),
        PostgresMagicLinkRequest => Settings(
            ("EVIDGATE:Identity:RateLimits:MagicLinkRequestLimit", "1"),
            ("EVIDGATE:Identity:RateLimits:MagicLinkRequestWindowSeconds", "3600"),
            ("EVIDGATE:Identity:RateLimits:MagicLinkRequestMaxKeys", "50000")),
        PostgresMagicLinkVerify => Settings(
            ("EVIDGATE:Identity:RateLimits:MagicLinkVerifyLimit", "1"),
            ("EVIDGATE:Identity:RateLimits:MagicLinkVerifyWindowSeconds", "3600"),
            ("EVIDGATE:Identity:RateLimits:MagicLinkVerifyMaxKeys", "50000")),
        _ => throw new ArgumentOutOfRangeException(nameof(limiter), limiter, "unknown limiter group"),
    };

    private static Dictionary<string, string?> Settings(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(pair => pair.Key, pair => (string?)pair.Value, StringComparer.Ordinal);

    // The CI exchange answers not_configured before its limiter unless both secrets exist.
    private static void ConfigureCi(IServiceCollection services) =>
        services.PostConfigure<CiAuthOptions>(options =>
        {
            options.SigningKey = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
            options.Pepper = Convert.ToBase64String(Enumerable.Repeat((byte)8, 32).ToArray());
        });

    private sealed record AnonymousRow(string Method, string Template, string Limiter);

    private sealed record PreAuthRow(string Method, string Template);
}
