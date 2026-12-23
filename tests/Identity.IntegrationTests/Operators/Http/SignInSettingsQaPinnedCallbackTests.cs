using System.Net;
using System.Text.Json;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Completion;
using Identity.IntegrationTests.Login.Entra;
using Identity.IntegrationTests.Login.Google;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// QA callback cases of sign-in settings: an older cookie payload version is refused, a callback pinned to
/// the deployment pair before a publish still completes with that pair, and refusals after rotation keep
/// their status, code and public answer with no session.
/// </summary>
[Trait("Category", "Docker")]
public sealed class SignInSettingsQaPinnedCallbackTests(DatabaseFixture fixture)
{
    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task A_state_cookie_of_the_previous_payload_version_is_refused_without_an_exchange(
        string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        var id = provider.NewClientId("legacy");
        var secret = SignInProvider.NewSecret("legacy");
        await scenario.PublishPairAsync(id, secret);
        await scenario.EnrollAsync();
        await scenario.AssertLoginUsesAsync(id, secret);

        var started = await scenario.Rig.StartAsync(scenario.Host, provider);
        started.Status.ShouldBe(HttpStatusCode.Found);
        started.Pending.ShouldNotBeNull();
        var pending = started.Pending!;

        // The version-2 payload the previous build wrote: Purpose and LinkUserId, no client pin.
        var legacyJson = JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["Version"] = 2,
            ["Provider"] = pending.Provider,
            ["State"] = pending.State,
            ["Nonce"] = pending.Nonce,
            ["Verifier"] = pending.Verifier,
            ["ReturnUrl"] = pending.ReturnUrl,
            ["IssuedAt"] = pending.IssuedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["Purpose"] = LoginStatePayload.PurposeLogin,
            ["LinkUserId"] = null,
        });
        var legacyCookie = scenario.Host.Services
            .GetRequiredService<IDataProtectionProvider>()
            .CreateProtector(LoginStateCookie.ProtectorPurpose)
            .Protect(legacyJson);

        var sessionsBefore = await scenario.SessionCountAsync();
        var callsBefore = scenario.Rig.Endpoint.Calls.Count;
        using var request = LoginCompletionTestHost.CallbackRequest(
            provider.Name, legacyCookie, pending.State, "code-legacy-" + Guid.CreateVersion7().ToString("N"));
        using var response = await scenario.Client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, body);
        SignInRig.ErrorCodeOf(body).ShouldBe("token_invalid");
        body.ShouldContain("start it again");
        LoginCompletionTestHost.SessionCookieValue(response).ShouldBeNull();
        (await scenario.SessionCountAsync()).ShouldBe(sessionsBefore);
        scenario.Rig.Endpoint.Calls.Count.ShouldBe(callsBefore);
        await scenario.AssertLoginUsesAsync(id, secret);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Callback_after_a_pair_is_published_finishes_with_the_pinned_deployment_pair(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        await scenario.EnrollAsync();

        var started = await scenario.Rig.StartAsync(scenario.Host, provider);
        started.Status.ShouldBe(HttpStatusCode.Found);
        started.ClientId.ShouldBe(provider.DeployedClientId);
        started.Pending.ShouldNotBeNull();
        started.Pending!.SecretVersion.ShouldBeNull();

        var publishedId = provider.NewClientId("mid-flight");
        var publishedSecret = SignInProvider.NewSecret("mid-flight");
        await scenario.PublishPairAsync(publishedId, publishedSecret);

        var sessionsBefore = await scenario.SessionCountAsync();
        var answer = await scenario.Rig.CompleteAsync(scenario.Host, provider, started);

        answer.Status.ShouldBe(HttpStatusCode.Found, answer.Body);
        answer.SessionCookie.ShouldNotBeNullOrEmpty();
        answer.Exchange.ShouldNotBeNull();
        answer.Exchange!.ClientId.ShouldBe(provider.DeployedClientId);
        answer.Exchange.Secret.ShouldBe(provider.DeployedClientSecret);
        (await scenario.SessionCountAsync()).ShouldBe(sessionsBefore + 1);
        await scenario.AssertLoginUsesAsync(publishedId, publishedSecret);
    }

    [Fact]
    public async Task After_rotation_refused_entra_tenant_issuer_and_unknown_user_keep_status_code_answer_and_no_session()
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, SignInProvider.Entra.Name);
        var provider = scenario.Provider;
        var firstId = provider.NewClientId("first");
        var firstSecret = SignInProvider.NewSecret("first");
        await scenario.PublishPairAsync(firstId, firstSecret);
        await scenario.EnrollAsync();
        await scenario.AssertLoginUsesAsync(firstId, firstSecret);

        var unknownObject = Guid.CreateVersion7();
        var wrongIssuer = "https://login.microsoftonline.com/" + FakeEntraIdp.OtherTenantId.ToString("D") + "/v2.0";
        var tenantBefore = await ProbeEntraAsync(scenario, spec => spec.TenantId = FakeEntraIdp.OtherTenantId);
        var issuerBefore = await ProbeEntraAsync(scenario, spec => spec.Issuer = wrongIssuer);
        var unknownBefore = await ProbeEntraAsync(scenario, spec => spec.ObjectId = unknownObject);
        tenantBefore.Status.ShouldBe(HttpStatusCode.Forbidden);
        tenantBefore.ErrorCode.ShouldBe("no_membership");
        issuerBefore.Status.ShouldBe(HttpStatusCode.Unauthorized);
        issuerBefore.ErrorCode.ShouldBe("token_invalid");
        unknownBefore.Status.ShouldBe(HttpStatusCode.Forbidden);
        unknownBefore.ErrorCode.ShouldBe("no_membership");

        var secondId = provider.NewClientId("second");
        var secondSecret = SignInProvider.NewSecret("second");
        await scenario.PublishPairAsync(secondId, secondSecret);
        await scenario.AssertLoginUsesAsync(secondId, secondSecret);

        var tenantAfter = await ProbeEntraAsync(scenario, spec => spec.TenantId = FakeEntraIdp.OtherTenantId);
        var issuerAfter = await ProbeEntraAsync(scenario, spec => spec.Issuer = wrongIssuer);
        var unknownAfter = await ProbeEntraAsync(scenario, spec => spec.ObjectId = unknownObject);
        AssertSameRefusal(tenantAfter, tenantBefore);
        AssertSameRefusal(issuerAfter, issuerBefore);
        AssertSameRefusal(unknownAfter, unknownBefore);
    }

    [Fact]
    public async Task After_rotation_refused_google_issuer_and_unknown_user_keep_status_code_answer_and_no_session()
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, SignInProvider.Google.Name);
        var provider = scenario.Provider;
        var firstId = provider.NewClientId("first");
        var firstSecret = SignInProvider.NewSecret("first");
        await scenario.PublishPairAsync(firstId, firstSecret);
        await scenario.EnrollAsync();
        await scenario.AssertLoginUsesAsync(firstId, firstSecret);

        var unknownSubject = "qa-unknown-" + Guid.CreateVersion7().ToString("N");
        var wrongIssuer = "https://accounts.qa-attacker.test";
        var issuerBefore = await ProbeGoogleAsync(scenario, (signing, _) => signing.Issuer = wrongIssuer);
        var unknownBefore = await ProbeGoogleAsync(scenario, (_, claims) => claims["sub"] = unknownSubject);
        issuerBefore.Status.ShouldBe(HttpStatusCode.Unauthorized);
        issuerBefore.ErrorCode.ShouldBe("token_invalid");
        unknownBefore.Status.ShouldBe(HttpStatusCode.Forbidden);
        unknownBefore.ErrorCode.ShouldBe("no_membership");

        var secondId = provider.NewClientId("second");
        var secondSecret = SignInProvider.NewSecret("second");
        await scenario.PublishPairAsync(secondId, secondSecret);
        await scenario.AssertLoginUsesAsync(secondId, secondSecret);

        var issuerAfter = await ProbeGoogleAsync(scenario, (signing, _) => signing.Issuer = wrongIssuer);
        var unknownAfter = await ProbeGoogleAsync(scenario, (_, claims) => claims["sub"] = unknownSubject);
        AssertSameRefusal(issuerAfter, issuerBefore);
        AssertSameRefusal(unknownAfter, unknownBefore);
    }

    private static async Task<ObservedRefusal> ProbeGoogleAsync(
        SignInScenario scenario, Action<GoogleTokenSigning, Dictionary<string, object>> google)
    {
        var sessionsBefore = await scenario.SessionCountAsync();
        var start = await scenario.Rig.StartAsync(scenario.Host, scenario.Provider);
        start.Status.ShouldBe(HttpStatusCode.Found);
        var answer = await scenario.Rig.CompleteAsync(scenario.Host, scenario.Provider, start, google: google);

        answer.SessionCookie.ShouldBeNull();
        (await scenario.SessionCountAsync()).ShouldBe(sessionsBefore);
        answer.Body.ShouldNotBeNullOrEmpty();

        return new ObservedRefusal(
            answer.Status, answer.ErrorCode, EntraTenantPolicyTests.PublicAnswer(answer.Body));
    }

    private static async Task<ObservedRefusal> ProbeEntraAsync(
        SignInScenario scenario, Action<EntraTokenSpec> spec)
    {
        var sessionsBefore = await scenario.SessionCountAsync();
        var start = await scenario.Rig.StartAsync(scenario.Host, scenario.Provider);
        start.Status.ShouldBe(HttpStatusCode.Found);
        var answer = await scenario.Rig.CompleteAsync(scenario.Host, scenario.Provider, start, entra: spec);

        answer.SessionCookie.ShouldBeNull();
        (await scenario.SessionCountAsync()).ShouldBe(sessionsBefore);
        answer.Body.ShouldNotBeNullOrEmpty();

        return new ObservedRefusal(
            answer.Status, answer.ErrorCode, EntraTenantPolicyTests.PublicAnswer(answer.Body));
    }

    private static void AssertSameRefusal(ObservedRefusal after, ObservedRefusal before)
    {
        after.Status.ShouldBe(before.Status);
        after.ErrorCode.ShouldBe(before.ErrorCode);
        after.PublicAnswer.ShouldBe(before.PublicAnswer);
    }

    private sealed record ObservedRefusal(HttpStatusCode Status, string? ErrorCode, string PublicAnswer);
}
