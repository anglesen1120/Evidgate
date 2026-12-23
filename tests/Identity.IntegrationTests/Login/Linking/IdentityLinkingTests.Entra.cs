using System.Net;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Modules.Identity.Login;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Login.Linking;

/// <summary>
/// Entra linking cases: an off Entra answers 404 like an unknown provider on start, callback and link; the
/// same verified address under Google and Entra never merges into one account.
/// </summary>
public sealed partial class IdentityLinkingTests
{
    private const string Entra = "entra";

    private static readonly Guid EntraTenant = new("c1d2e3f4-0a1b-4c2d-9e3f-4a5b6c7d8e9f");

    [Fact]
    public async Task UnconfiguredEntra_OnStartCallbackAndLink_Answers404NotFound()
    {
        using var host = LinkTestHost.Start(
            Fixture,
            LinkTestHost.Provider(LinkTestHost.Google, GoogleSubject, Email),
            new FakeLoginProvider(Entra) { IsConfigured = false, HiddenWithoutClient = true });
        using var client = host.CreateLinkClient();

        var (_, session, _) = await MemberAsync(host, client, LinkTestHost.Google, GoogleSubject);

        using (var start = await client.GetAsync("/v1/auth/oidc/entra/start", TestContext.Current.CancellationToken))
        {
            start.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await LinkTestHost.ErrorCodeAsync(start)).ShouldBe(ApiErrorCode.NotFound);
        }

        using (var callback = await client.GetAsync(
            "/v1/auth/oidc/entra/callback?code=authorization-code&state=state",
            TestContext.Current.CancellationToken))
        {
            callback.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await LinkTestHost.ErrorCodeAsync(callback)).ShouldBe(ApiErrorCode.NotFound);
        }

        using var link = await LinkTestHost.SendAsync(client, HttpMethod.Post, "/link/entra", session);

        link.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await LinkTestHost.ErrorCodeAsync(link)).ShouldBe(ApiErrorCode.NotFound);
    }

    [Fact]
    public async Task TwoOidcProviders_SameVerifiedEmail_CreateTwoAccounts()
    {
        using var host = LinkTestHost.Start(
            Fixture,
            LinkTestHost.Provider(LinkTestHost.Google, GoogleSubject, Email),
            new FakeLoginProvider(Entra)
            {
                Result = LoginProviderResult.Ok(
                    new VerifiedIdentity(Entra, $"{EntraTenant:D}:entra-object-1", Email, EmailVerified: true, "Entra Member", EntraTenantId: EntraTenant)),
            });
        using var client = host.CreateLinkClient();

        using (var google = await host.SignInAsync(client, LinkTestHost.Google))
        {
            google.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await LinkTestHost.ErrorCodeAsync(google)).ShouldBe(ApiErrorCode.NoMembership);
        }

        using (var entra = await host.SignInAsync(client, Entra))
        {
            entra.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await LinkTestHost.ErrorCodeAsync(entra)).ShouldBe(ApiErrorCode.NoMembership);
        }

        var googleUser = (await host.UserIdAsync(LinkTestHost.Google, GoogleSubject)).ShouldNotBeNull();
        var entraUser = (await host.UserIdAsync(Entra, $"{EntraTenant:D}:entra-object-1")).ShouldNotBeNull();
        entraUser.ShouldNotBe(googleUser, "a verified address at two providers is never one identity");
    }
}
