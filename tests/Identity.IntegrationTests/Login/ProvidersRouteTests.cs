using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Modules.Identity.Login;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Login;

/// <summary>
/// The sign-in page's provider list (<c>GET /v1/auth/providers</c>): configured providers only, from the closed
/// set, plus <c>magic_link</c>, with no store, no tenant and no credential in the body; an off Entra is not
/// listed and its routes answer
/// like an unknown provider; the list is throttled by the login limiter.
/// </summary>
// The assembly fixture of this project (DatabaseFixture) needs Docker, so the smoke build, which has none, skips Category=Docker.
[Trait("Category", "Docker")]
public sealed class ProvidersRouteTests(DatabaseFixture fixture)
    : CatalogueTestBase(fixture, DatabaseIsolation.Dedicated)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Providers_ListsOnlyTheConfiguredOnes_WithNoStore()
    {
        using var host = LoginTestHost.Start(
            Fixture,
            new MutableClock(Now),
            new FakeLoginProvider("google"),
            new FakeLoginProvider("entra"));
        using var client = host.CreateLoginClient();

        using var response = await client.GetAsync("/v1/auth/providers", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.ShouldBeTrue("the list is deployment state and must never be cached");
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldBe(
            """{"providers":["google","entra"],"magic_link":false}""",
            "the closed list of configured provider names and whether the mail link can be requested; nothing else");
    }

    [Fact]
    public async Task Providers_HidesAnUnconfiguredOrNotOfferedProvider()
    {
        using var host = LoginTestHost.Start(
            Fixture,
            new MutableClock(Now),
            new FakeLoginProvider("google"),
            new FakeLoginProvider("entra") { IsConfigured = false });
        using var client = host.CreateLoginClient();

        using var response = await client.GetAsync("/v1/auth/providers", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var listed = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        listed.GetProperty("providers").EnumerateArray().Select(x => x.GetString()).ShouldBe(["google"]);
    }

    [Fact]
    public async Task Providers_IsAnonymous_AndAnswersWithNoCredential()
    {
        using var host = LoginTestHost.Start(Fixture, new MutableClock(Now), new FakeLoginProvider("google"));
        using var client = host.CreateLoginClient();

        using var response = await client.GetAsync("/v1/auth/providers", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, "pre-tenant and anonymous: no cookie, no bearer, no X-Evidgate-Org");
    }

    [Fact]
    public async Task UnconfiguredEntra_OnStartCallbackAndLink_Answers404NotFound()
    {
        // The host's own Entra provider is unconfigured, so it is not offered: the route behaves as if it did not exist.
        using var host = LoginTestHost.Start(Fixture, new MutableClock(Now), new FakeLoginProvider("google"));
        using var client = host.CreateLoginClient();

        using (var start = await client.GetAsync("/v1/auth/oidc/entra/start", TestContext.Current.CancellationToken))
        {
            start.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await LoginTestHost.ErrorCodeAsync(start)).ShouldBe(ApiErrorCode.NotFound);
        }

        using (var callback = await client.GetAsync(
            "/v1/auth/oidc/entra/callback?code=authorization-code&state=state",
            TestContext.Current.CancellationToken))
        {
            callback.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await LoginTestHost.ErrorCodeAsync(callback)).ShouldBe(ApiErrorCode.NotFound);
        }
    }

    [Fact]
    public async Task Providers_SpendsTheLoginLimiter_AndAnswers429()
    {
        using var host = LoginTestHost.Start(Fixture, new MutableClock(Now), new FakeLoginProvider("google"));
        using var client = host.CreateLoginClient();
        var cancellationToken = TestContext.Current.CancellationToken;

        for (var attempt = 0; attempt < 20; attempt++)
        {
            using var allowed = await client.GetAsync("/v1/auth/providers", cancellationToken);
            allowed.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using var throttled = await client.GetAsync("/v1/auth/providers", cancellationToken);

        throttled.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await LoginTestHost.BodyAsync(throttled)).ShouldContain(ApiErrorCode.RateLimited);
    }
}
