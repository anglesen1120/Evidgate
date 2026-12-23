using System.Net;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Completion;
using Identity.IntegrationTests.Login.Entra;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>A login pins the pair it started with; rotation never upgrades or strands it silently.</summary>
[Trait("Category", "Docker")]
public sealed class SignInSettingsPinnedVersionTests(DatabaseFixture fixture)
{
    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Login_started_before_rotation_finishes_with_its_pinned_secret_version(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        var firstId = provider.NewClientId("first");
        var firstSecret = SignInProvider.NewSecret("first");
        await scenario.PublishPairAsync(firstId, firstSecret);
        await scenario.EnrollAsync();
        await scenario.AssertLoginUsesAsync(firstId, firstSecret);
        var started = await scenario.Rig.StartAsync(scenario.Host, provider);
        started.Status.ShouldBe(HttpStatusCode.Found);
        started.ClientId.ShouldBe(firstId);
        started.Pending!.SecretVersion.ShouldNotBeNull();

        var secondId = provider.NewClientId("second");
        var secondSecret = SignInProvider.NewSecret("second");
        await scenario.PublishPairAsync(secondId, secondSecret);
        (await SettingsConsumer.ReadFreshSecretAsync(
            scenario.Host, SignInSettings.ClientSecret, provider.Group)).ShouldBe(secondSecret);
        var sessionsBefore = await scenario.SessionCountAsync();

        var answer = await scenario.Rig.CompleteAsync(scenario.Host, provider, started);

        answer.Status.ShouldBe(HttpStatusCode.Found, answer.Body);
        answer.SessionCookie.ShouldNotBeNullOrEmpty();
        answer.Exchange.ShouldNotBeNull();
        answer.Exchange!.ClientId.ShouldBe(firstId);
        answer.Exchange.Secret.ShouldBe(firstSecret);
        (await scenario.SessionCountAsync()).ShouldBe(sessionsBefore + 1);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Login_pinned_to_a_retired_secret_version_gets_401_start_again_with_no_session_row(
        string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        var firstId = provider.NewClientId("first");
        var firstSecret = SignInProvider.NewSecret("first");
        await scenario.PublishPairAsync(firstId, firstSecret);
        await scenario.EnrollAsync();
        await scenario.AssertLoginUsesAsync(firstId, firstSecret);
        var started = await scenario.Rig.StartAsync(scenario.Host, provider);
        started.Pending!.SecretVersion.ShouldNotBeNull();

        var secondId = provider.NewClientId("second");
        var secondSecret = SignInProvider.NewSecret("second");
        await scenario.PublishPairAsync(secondId, secondSecret);
        await SettingsDb.ExecuteAsync(
            scenario.Database,
            """
            update public.platform_secret_version
               set created_at = now() - interval '2 hours'
             where group_name = @group;
            update public.platform_secret_version
               set superseded_at = now() - interval '2 hours'
             where group_name = @group and state = 'superseded';
            """,
            ("group", provider.Group));
        await SettingsRetire.RunAsync(scenario.Database);
        var sessionsBefore = await scenario.SessionCountAsync();
        var callsBefore = scenario.Rig.Endpoint.Calls.Count;

        var answer = await scenario.Rig.CompleteAsync(scenario.Host, provider, started);

        answer.Status.ShouldBe(HttpStatusCode.Unauthorized, answer.Body);
        answer.ErrorCode.ShouldBe("token_invalid");
        answer.Body.ShouldContain("start it again");
        answer.SessionCookie.ShouldBeNull();
        (await scenario.SessionCountAsync()).ShouldBe(sessionsBefore);
        scenario.Rig.Endpoint.Calls.Count.ShouldBe(callsBefore);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Start_on_a_host_whose_refresher_does_not_run_reads_the_published_pair(string providerName)
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        await using var rig = new SignInRig(world);
        var provider = SignInProvider.Named(providerName);
        using var primary = rig.NewHost();
        using var stale = rig.NewHost(listen: false, poll: TimeSpan.FromHours(1));
        var actor = await world.SignInOperatorAsync(primary);
        await rig.EnrollAsync(stale, provider);
        var deployed = await rig.LoginAsync(stale, provider);
        deployed.Start.ClientId.ShouldBe(provider.DeployedClientId);

        var clientId = provider.NewClientId("fresh");
        var secret = SignInProvider.NewSecret("fresh");
        rig.Endpoint.Accept(clientId, secret);
        var baseline = await SettingsApi.ViewAsync(actor, provider.Group);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var published = await SettingsApi.PublishAsync(
            actor, baseline.ETag, SignInScenario.Json(clientId, secret), provider.Group);
        published.Status.ShouldBe(HttpStatusCode.OK, published.Body);

        var started = await rig.StartAsync(stale, provider);

        started.Status.ShouldBe(HttpStatusCode.Found);
        started.ClientId.ShouldBe(clientId);
        var answer = await rig.CompleteAsync(stale, provider, started);
        answer.Status.ShouldBe(HttpStatusCode.Found, answer.Body);
        answer.Exchange.ShouldNotBeNull();
        answer.Exchange!.ClientId.ShouldBe(clientId);
        answer.Exchange.Secret.ShouldBe(secret);
    }

    [Fact]
    public async Task After_rotation_refused_entra_tenants_wrong_issuers_and_unknown_users_keep_the_same_answer()
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, SignInProvider.Entra.Name);
        var provider = scenario.Provider;
        var firstId = provider.NewClientId("first");
        var firstSecret = SignInProvider.NewSecret("first");
        await scenario.PublishPairAsync(firstId, firstSecret);
        await scenario.EnrollAsync();
        await scenario.AssertLoginUsesAsync(firstId, firstSecret);

        var unknownObject = Guid.CreateVersion7();
        var disallowedBefore = await ProbeAsync(scenario, spec => spec.TenantId = FakeEntraIdp.OtherTenantId);
        var issuerBefore = await ProbeAsync(scenario, spec => spec.Issuer =
            "https://login.microsoftonline.com/" + FakeEntraIdp.OtherTenantId.ToString("D") + "/v2.0");
        var unknownBefore = await ProbeAsync(scenario, spec => spec.ObjectId = unknownObject);
        disallowedBefore.Status.ShouldBe(HttpStatusCode.Forbidden);
        disallowedBefore.ErrorCode.ShouldBe("no_membership");
        issuerBefore.Status.ShouldBe(HttpStatusCode.Unauthorized);
        issuerBefore.ErrorCode.ShouldBe("token_invalid");
        unknownBefore.Status.ShouldBe(HttpStatusCode.Forbidden);
        unknownBefore.ErrorCode.ShouldBe("no_membership");

        var secondId = provider.NewClientId("second");
        var secondSecret = SignInProvider.NewSecret("second");
        await scenario.PublishPairAsync(secondId, secondSecret);
        await scenario.AssertLoginUsesAsync(secondId, secondSecret);

        var disallowedAfter = await ProbeAsync(scenario, spec => spec.TenantId = FakeEntraIdp.OtherTenantId);
        var issuerAfter = await ProbeAsync(scenario, spec => spec.Issuer =
            "https://login.microsoftonline.com/" + FakeEntraIdp.OtherTenantId.ToString("D") + "/v2.0");
        var unknownAfter = await ProbeAsync(scenario, spec => spec.ObjectId = unknownObject);
        disallowedAfter.PublicAnswer.ShouldBe(disallowedBefore.PublicAnswer);
        issuerAfter.PublicAnswer.ShouldBe(issuerBefore.PublicAnswer);
        unknownAfter.PublicAnswer.ShouldBe(unknownBefore.PublicAnswer);
    }

    private static async Task<RefusalProbe> ProbeAsync(SignInScenario scenario, Action<EntraTokenSpec> spec)
    {
        var start = await scenario.Rig.StartAsync(scenario.Host, scenario.Provider);
        start.Status.ShouldBe(HttpStatusCode.Found);
        var answer = await scenario.Rig.CompleteAsync(scenario.Host, scenario.Provider, start, entra: spec);
        return new RefusalProbe(answer.Status, answer.ErrorCode, EntraTenantPolicyTests.PublicAnswer(answer.Body));
    }

    private sealed record RefusalProbe(HttpStatusCode Status, string? ErrorCode, string PublicAnswer);
}
