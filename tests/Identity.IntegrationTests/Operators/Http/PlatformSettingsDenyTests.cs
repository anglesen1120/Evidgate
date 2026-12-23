using System.Net;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Acceptance 8: every non-operator credential, stale session and missing proof fails on every new route.</summary>
[Trait("Category", "Docker")]
public sealed class PlatformSettingsDenyTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Tenant_ci_api_and_public_host_requests_are_refused_on_every_settings_route()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(new SettingsHostConfig { TenantSurface = true });
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var (tenantClient, tenant) = await world.SignInTenantAsync(host);
        var credentials = await OperatorHttpTenantCredentials.MintAsync(
            tenantClient, tenant, host.Clock.GetUtcNow().AddDays(5));
        var before = await SettingsDb.StateAsync(world.Database);
        using var operatorClient = host.CreateOperatorClient();
        using var publicClient = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(OperatorHttpTenantCredentials.CustomerOrigin, UriKind.Absolute),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });

        foreach (var route in Routes(baseline.ETag))
        {
            await AssertRefusedAsync(operatorClient, route, HttpStatusCode.Unauthorized, "unauthenticated", request =>
            {
                request.Headers.Add("Cookie", SessionCookieNames.Session + "=" + tenant.SessionCookie);
                request.Headers.Add("X-Evidgate-Org", tenant.OrgId.ToString("D"));
            });
            await AssertRefusedAsync(operatorClient, route, HttpStatusCode.Unauthorized, "unauthenticated", request =>
                request.Headers.Add("Authorization", "Bearer " + credentials.CiToken));
            await AssertRefusedAsync(operatorClient, route, HttpStatusCode.Unauthorized, "unauthenticated", request =>
                request.Headers.Add("Authorization", "Bearer " + credentials.ApiToken));
            await AssertRefusedAsync(publicClient, route, HttpStatusCode.NotFound, null, request =>
            {
                request.Headers.TryAddWithoutValidation("Cookie", actor.Signed.CookieHeader);
                if (route.Method != HttpMethod.Get)
                {
                    request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
                    request.Headers.Add("X-XSRF-TOKEN", actor.Signed.XsrfToken);
                }
            });
        }

        (await SettingsDb.StateAsync(world.Database)).ShouldBe(before);
        var positive = await SettingsApi.PublishAsync(actor, baseline.ETag, SettingsApi.PublishJson(31));
        positive.Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Expired_and_removed_operators_and_missing_or_foreign_proofs_are_refused_with_nothing_changed()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var expired = await world.SignInOperatorAsync(host);
        await host.ExecuteOwnerSqlAsync(
            """
            update public.platform_operator_session s
               set idle_expires_at = now() - interval '1 second'
              from public.platform_operator o
             where s.operator_id = o.id and o.subject = @subject and s.revoked_at is null
            """,
            ("subject", expired.Subject));
        var removed = await world.SignInOperatorAsync(host);
        await host.DisableOperatorAsync(removed.Subject);
        var before = await SettingsDb.StateAsync(world.Database);
        using var operatorClient = host.CreateOperatorClient();

        var routes = Routes(baseline.ETag);
        foreach (var route in routes)
        {
            await AssertRefusedAsync(operatorClient, route, HttpStatusCode.Unauthorized, "unauthenticated", request =>
                ApplyOperatorCredentials(request, expired, route.Method));
            await AssertRefusedAsync(operatorClient, route, HttpStatusCode.Unauthorized, "unauthenticated", request =>
                ApplyOperatorCredentials(request, removed, route.Method));
        }

        var put = routes.Single(route => route.Method == HttpMethod.Put);
        var noProof = await SettingsApi.SendOperatorAsync(
            actor, HttpMethod.Put, SettingsApi.ViewPath(), put.Json, put.IfMatch, proof: false);
        noProof.Status.ShouldBe(HttpStatusCode.Forbidden);
        noProof.ErrorCode.ShouldBe("csrf_failed");
        var foreignOrigin = await SettingsApi.SendOperatorAsync(
            actor, HttpMethod.Put, SettingsApi.ViewPath(), put.Json, put.IfMatch,
            proof: true, origin: "https://another-host.evidgate.test");
        foreignOrigin.Status.ShouldBe(HttpStatusCode.Forbidden);
        foreignOrigin.ErrorCode.ShouldBe("csrf_failed");
        var missingOrigin = await SettingsApi.SendOperatorAsync(
            actor, HttpMethod.Put, SettingsApi.ViewPath(), put.Json, put.IfMatch, proof: true, origin: null);
        missingOrigin.Status.ShouldBe(HttpStatusCode.Forbidden);
        missingOrigin.ErrorCode.ShouldBe("csrf_failed");

        (await SettingsDb.StateAsync(world.Database)).ShouldBe(before);
        var positive = await SettingsApi.PublishAsync(actor, baseline.ETag, SettingsApi.PublishJson(31));
        positive.Status.ShouldBe(HttpStatusCode.OK);
    }

    private static (HttpMethod Method, string Path, string? Json, string? IfMatch)[] Routes(string? etag) =>
    [
        (HttpMethod.Get, SettingsApi.ViewPath(), null, null),
        (HttpMethod.Get, SettingsApi.HistoryPath(), null, null),
        (HttpMethod.Put, SettingsApi.ViewPath(), SettingsApi.PublishJson(31), etag),
    ];

    internal static async Task AssertRefusedAsync(
        HttpClient client,
        (HttpMethod Method, string Path, string? Json, string? IfMatch) route,
        HttpStatusCode status,
        string? code,
        Action<HttpRequestMessage> authorize)
    {
        var answer = await SettingsApi.SendRawAsync(client, route.Method, route.Path, authorize, route.Json, route.IfMatch);
        answer.Status.ShouldBe(status, $"{route.Method} {route.Path}");
        if (code is not null)
        {
            answer.ErrorCode.ShouldBe(code, $"{route.Method} {route.Path}");
        }
    }

    internal static void ApplyOperatorCredentials(HttpRequestMessage request, SettingsActor actor, HttpMethod method)
    {
        request.Headers.TryAddWithoutValidation("Cookie", actor.Signed.CookieHeader);
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
            request.Headers.Add("X-XSRF-TOKEN", actor.Signed.XsrfToken);
        }
    }
}
