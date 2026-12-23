using System.Net;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Every non-operator credential, expired session and missing proof is refused on both sign-in groups.</summary>
[Trait("Category", "Docker")]
public sealed class SignInSettingsDenyTests(DatabaseFixture fixture)
{
    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Tenant_ci_and_api_tokens_and_the_public_host_are_refused_with_nothing_changed(string providerName)
    {
        var provider = SignInProvider.Named(providerName);
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(new SettingsHostConfig { TenantSurface = true });
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor, provider.Group);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var (tenantClient, tenant) = await world.SignInTenantAsync(host);
        var credentials = await OperatorHttpTenantCredentials.MintAsync(
            tenantClient, tenant, host.Clock.GetUtcNow().AddDays(5));
        var before = await SettingsDb.StateAsync(world.Database, provider.Group);
        using var operatorClient = host.CreateOperatorClient();
        using var publicClient = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(OperatorHttpTenantCredentials.CustomerOrigin, UriKind.Absolute),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });

        foreach (var route in Routes(provider, baseline.ETag))
        {
            await PlatformSettingsDenyTests.AssertRefusedAsync(
                operatorClient, route, HttpStatusCode.Unauthorized, "unauthenticated", request =>
                {
                    request.Headers.Add("Cookie", SessionCookieNames.Session + "=" + tenant.SessionCookie);
                    request.Headers.Add("X-Evidgate-Org", tenant.OrgId.ToString("D"));
                });
            await PlatformSettingsDenyTests.AssertRefusedAsync(
                operatorClient, route, HttpStatusCode.Unauthorized, "unauthenticated", request =>
                    request.Headers.Add("Authorization", "Bearer " + credentials.CiToken));
            await PlatformSettingsDenyTests.AssertRefusedAsync(
                operatorClient, route, HttpStatusCode.Unauthorized, "unauthenticated", request =>
                    request.Headers.Add("Authorization", "Bearer " + credentials.ApiToken));
            await PlatformSettingsDenyTests.AssertRefusedAsync(
                publicClient, route, HttpStatusCode.NotFound, null, request =>
                {
                    request.Headers.TryAddWithoutValidation("Cookie", actor.Signed.CookieHeader);
                    if (route.Method != HttpMethod.Get)
                    {
                        request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
                        request.Headers.Add("X-XSRF-TOKEN", actor.Signed.XsrfToken);
                    }
                });
        }

        (await SettingsDb.StateAsync(world.Database, provider.Group)).ShouldBe(before);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Expired_and_removed_operators_and_missing_or_foreign_proofs_are_refused_on_both_groups(
        string providerName)
    {
        var provider = SignInProvider.Named(providerName);
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(new SettingsHostConfig { TenantSurface = true });
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor, provider.Group);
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
        var before = await SettingsDb.StateAsync(world.Database, provider.Group);
        using var operatorClient = host.CreateOperatorClient();
        var routes = Routes(provider, baseline.ETag);

        foreach (var route in routes)
        {
            await PlatformSettingsDenyTests.AssertRefusedAsync(
                operatorClient, route, HttpStatusCode.Unauthorized, "unauthenticated", request =>
                    PlatformSettingsDenyTests.ApplyOperatorCredentials(request, expired, route.Method));
            await PlatformSettingsDenyTests.AssertRefusedAsync(
                operatorClient, route, HttpStatusCode.Unauthorized, "unauthenticated", request =>
                    PlatformSettingsDenyTests.ApplyOperatorCredentials(request, removed, route.Method));
        }

        var put = routes.Single(route => route.Method == HttpMethod.Put);
        var noProof = await SettingsApi.SendOperatorAsync(
            actor, HttpMethod.Put, SettingsApi.ViewPath(provider.Group), put.Json, put.IfMatch, proof: false);
        noProof.Status.ShouldBe(HttpStatusCode.Forbidden);
        noProof.ErrorCode.ShouldBe("csrf_failed");
        var foreignOrigin = await SettingsApi.SendOperatorAsync(
            actor, HttpMethod.Put, SettingsApi.ViewPath(provider.Group), put.Json, put.IfMatch,
            proof: true, origin: "https://another-host.evidgate.test");
        foreignOrigin.Status.ShouldBe(HttpStatusCode.Forbidden);
        foreignOrigin.ErrorCode.ShouldBe("csrf_failed");
        var missingOrigin = await SettingsApi.SendOperatorAsync(
            actor, HttpMethod.Put, SettingsApi.ViewPath(provider.Group), put.Json, put.IfMatch, proof: true, origin: null);
        missingOrigin.Status.ShouldBe(HttpStatusCode.Forbidden);
        missingOrigin.ErrorCode.ShouldBe("csrf_failed");

        (await SettingsDb.StateAsync(world.Database, provider.Group)).ShouldBe(before);
        (await SettingsApi.ViewAsync(actor, provider.Group)).Status.ShouldBe(HttpStatusCode.OK);
    }

    private static (HttpMethod Method, string Path, string? Json, string? IfMatch)[] Routes(
        SignInProvider provider, string? etag) =>
    [
        (HttpMethod.Get, SettingsApi.ViewPath(provider.Group), null, null),
        (HttpMethod.Get, SettingsApi.HistoryPath(provider.Group), null, null),
        (HttpMethod.Put, SettingsApi.ViewPath(provider.Group),
            SignInScenario.Json(provider.NewClientId("deny"), SignInProvider.NewSecret("deny")), etag),
    ];
}
