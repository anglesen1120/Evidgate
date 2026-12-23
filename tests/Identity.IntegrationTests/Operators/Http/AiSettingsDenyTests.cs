using System.Globalization;
using System.Net;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Every non-operator credential, missing proof, expired session and public host is refused on all four routes.</summary>
[Trait("Category", "Docker")]
public sealed class AiSettingsDenyTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Tenant_session_and_ci_token_are_refused_on_all_four_routes_with_nothing_changed()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new FakeProviderHandler();
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler) with { TenantSurface = true });
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var (tenantClient, tenant) = await world.SignInTenantAsync(host);
        var credentials = await OperatorHttpTenantCredentials.MintAsync(
            tenantClient, tenant, host.Clock.GetUtcNow().AddDays(5));
        var before = await AiSettingsDb.SnapshotAsync(world.Database);
        using var operatorClient = host.CreateOperatorClient();

        foreach (var route in Routes(baseline))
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
        }

        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
        handler.KeyChecks.ShouldBeEmpty();
    }

    [Fact]
    public async Task Missing_antiforgery_expired_session_and_public_host_are_refused_with_nothing_changed()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new FakeProviderHandler();
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler) with { TenantSurface = true });
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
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
        var before = await AiSettingsDb.SnapshotAsync(world.Database);
        using var operatorClient = host.CreateOperatorClient();
        using var publicClient = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(OperatorHttpTenantCredentials.CustomerOrigin, UriKind.Absolute),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });
        var routes = Routes(baseline);

        foreach (var route in routes)
        {
            await AssertRefusedAsync(operatorClient, route, HttpStatusCode.Unauthorized, "unauthenticated", request =>
                ApplyOperatorCredentials(request, expired));
            await AssertRefusedAsync(publicClient, route, HttpStatusCode.NotFound, null, request =>
            {
                ApplyOperatorCredentials(request, actor);
            });
        }

        foreach (var route in routes.Where(route => route.Method != HttpMethod.Get))
        {
            var noProof = await SettingsApi.SendOperatorAsync(
                actor, route.Method, route.Path, route.Json, route.IfMatch, proof: false);
            noProof.Status.ShouldBe(HttpStatusCode.Forbidden);
            noProof.ErrorCode.ShouldBe("csrf_failed");
        }

        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
        handler.KeyChecks.ShouldBeEmpty();
        (await AiSettingsHttp.ViewAiAsync(actor)).Status.ShouldBe(HttpStatusCode.OK);
    }

    private static (HttpMethod Method, string Path, string? Json, string? IfMatch)[] Routes(SettingsAnswer view) =>
    [
        (HttpMethod.Get, AiSettingsDefaults.AiPath, null, null),
        (HttpMethod.Put, AiSettingsDefaults.AiSettingsPath,
            AiSettingsHttp.PublishJson(
                AiSettingsDefaults.NewSmall,
                AiSettingsDefaults.NewLarge,
                AiSettingsDefaults.Marker("deny")),
            AiSettingsHttp.SettingsEtag(view)),
        (HttpMethod.Put, AiSettingsDefaults.CapPath,
            $$"""{"daily_cap_micro":{{(AiSettingsDefaults.BaselineCapMicro - 1).ToString(CultureInfo.InvariantCulture)}}}""",
            AiSettingsHttp.CapEtag(view)),
        (HttpMethod.Post, AiSettingsDefaults.SwitchPath,
            """{"mode":"shadow","reason":"deny"}""",
            "\"0\""),
    ];

    private static async Task AssertRefusedAsync(
        HttpClient client,
        (HttpMethod Method, string Path, string? Json, string? IfMatch) route,
        HttpStatusCode status,
        string? code,
        Action<HttpRequestMessage> authorize)
    {
        var answer = await SettingsApi.SendRawAsync(
            client, route.Method, route.Path, authorize, route.Json, route.IfMatch);
        answer.Status.ShouldBe(status, $"{route.Method} {route.Path}");
        if (code is not null)
        {
            answer.ErrorCode.ShouldBe(code, $"{route.Method} {route.Path}");
        }
    }

    private static void ApplyOperatorCredentials(HttpRequestMessage request, SettingsActor actor)
    {
        request.Headers.TryAddWithoutValidation("Cookie", actor.Signed.CookieHeader);
        if (request.Method != HttpMethod.Get)
        {
            request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
            request.Headers.Add("X-XSRF-TOKEN", actor.Signed.XsrfToken);
        }
    }
}
