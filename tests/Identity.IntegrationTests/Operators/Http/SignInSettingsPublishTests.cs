using System.Net;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Publishing a customer sign-in pair takes effect on running hosts without a restart.</summary>
[Trait("Category", "Docker")]
public sealed partial class SignInSettingsPublishTests(DatabaseFixture fixture)
{
    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Next_login_on_two_running_hosts_uses_the_published_pair_and_others_are_unaffected(string providerName)
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        await using var rig = new SignInRig(world);
        var provider = SignInProvider.Named(providerName);
        var other = provider == SignInProvider.Google ? SignInProvider.Entra : SignInProvider.Google;
        using var hostA = rig.NewHost();
        using var hostB = rig.NewHost();
        var actor = await world.SignInOperatorAsync(hostA);
        await rig.EnrollAsync(hostB, provider);
        await rig.EnrollAsync(hostB, other);
        var deployed = await rig.LoginAsync(hostB, provider);
        deployed.Start.ClientId.ShouldBe(provider.DeployedClientId);
        deployed.Answer.Exchange!.Secret.ShouldBe(provider.DeployedClientSecret);

        var clientId = provider.NewClientId("rotated");
        var secret = SignInProvider.NewSecret("rotated");
        rig.Endpoint.Accept(clientId, secret);
        var baseline = await SettingsApi.ViewAsync(actor, provider.Group);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var published = await SettingsApi.PublishAsync(
            actor, baseline.ETag, SignInScenario.Json(clientId, secret), provider.Group);
        published.Status.ShouldBe(HttpStatusCode.OK, published.Body);
        published.Fields.GetProperty(SignInSettings.ClientId).GetString().ShouldBe(clientId);

        foreach (var host in new[] { hostA, hostB })
        {
            var login = await rig.LoginAsync(host, provider);
            login.Start.ClientId.ShouldBe(clientId);
            login.Answer.Status.ShouldBe(HttpStatusCode.Found, login.Answer.Body);
            login.Answer.Exchange.ShouldNotBeNull();
            login.Answer.Exchange!.ClientId.ShouldBe(clientId);
            login.Answer.Exchange.Secret.ShouldBe(secret);
        }

        var unrelated = await rig.LoginAsync(hostB, other);
        unrelated.Start.ClientId.ShouldBe(other.DeployedClientId);
        unrelated.Answer.Exchange!.Secret.ShouldBe(other.DeployedClientSecret);
        unrelated.Answer.Status.ShouldBe(HttpStatusCode.Found, unrelated.Answer.Body);
        using var operatorClient = hostB.CreateOperatorClient();
        var staff = await hostB.SignInAsync(operatorClient, actor.Subject);
        staff.CookieHeader.ShouldNotBeNullOrEmpty();
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Blank_client_secret_is_refused_and_changes_nothing(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var baseline = await scenario.ViewAsync();
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await scenario.StateAsync();

        var refused = await scenario.PublishAsync(
            baseline.ETag, scenario.Provider.NewClientId("blank"), "   ");

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("request_invalid");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/secrets/" + SignInSettings.ClientSecret);
        AiSettingsHttp.ProblemReason(refused).ShouldBe("required");
        (await scenario.StateAsync()).ShouldBe(before);
        scenario.Rig.Endpoint.Calls.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task First_publish_without_a_secret_is_refused_as_required(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var baseline = await scenario.ViewAsync();
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await scenario.StateAsync();

        var refused = await scenario.PublishAsync(
            baseline.ETag, scenario.Provider.NewClientId("no-secret"));

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/secrets/" + SignInSettings.ClientSecret);
        AiSettingsHttp.ProblemReason(refused).ShouldBe("required");
        (await scenario.StateAsync()).ShouldBe(before);
        scenario.Rig.Endpoint.Calls.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task A_client_id_change_with_the_secret_omitted_re_proves_the_stored_secret(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        var firstId = provider.NewClientId("first");
        var firstSecret = SignInProvider.NewSecret("first");
        await scenario.PublishPairAsync(firstId, firstSecret);
        await scenario.EnrollAsync();
        await scenario.AssertLoginUsesAsync(firstId, firstSecret);

        var nextId = provider.NewClientId("next");
        scenario.Rig.Endpoint.Accept(nextId, firstSecret);
        var current = await scenario.ViewAsync();
        var changed = await scenario.PublishAsync(current.ETag, nextId);

        changed.Status.ShouldBe(HttpStatusCode.OK, changed.Body);
        changed.Fields.GetProperty(SignInSettings.ClientId).GetString().ShouldBe(nextId);
        (await SettingsConsumer.ReadFreshSecretAsync(
            scenario.Host, SignInSettings.ClientSecret, provider.Group)).ShouldBe(firstSecret);
        scenario.Rig.Endpoint.Calls.ShouldContain(call => call.ClientId == nextId && call.Secret == firstSecret);
        await scenario.AssertLoginUsesAsync(nextId, firstSecret);

        var rejectedId = provider.NewClientId("rejected");
        var before = await scenario.StateAsync();
        var refused = await scenario.PublishAsync((await scenario.ViewAsync()).ETag, rejectedId);
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/secrets/" + SignInSettings.ClientSecret);
        AiSettingsHttp.ProblemReason(refused).ShouldBe("client_rejected");
        (await scenario.StateAsync()).ShouldBe(before);
        await scenario.AssertLoginUsesAsync(nextId, firstSecret);
    }

    [Fact]
    public async Task Providers_without_a_usable_pair_are_unlisted_and_refuse_until_published()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        await using var rig = new SignInRig(world);
        using var host = rig.NewHost(deployed: false);
        var actor = await world.SignInOperatorAsync(host);
        var client = rig.CustomerClient(host);

        (await SignInRig.ProvidersAsync(client)).ShouldBeEmpty();
        (await rig.StartAsync(host, SignInProvider.Entra)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await rig.StartAsync(host, SignInProvider.Google)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);

        var publishedIds = new Dictionary<SignInProvider, string>();
        foreach (var provider in SignInProvider.All)
        {
            var clientId = provider.NewClientId("on");
            var secret = SignInProvider.NewSecret("on");
            rig.Endpoint.Accept(clientId, secret);
            var baseline = await SettingsApi.ViewAsync(actor, provider.Group);
            baseline.Status.ShouldBe(HttpStatusCode.OK);
            var published = await SettingsApi.PublishAsync(
                actor, baseline.ETag, SignInScenario.Json(clientId, secret), provider.Group);
            published.Status.ShouldBe(HttpStatusCode.OK, published.Body);
            (await SettingsConsumer.WaitForAppliedAsync(
                    host, published.Sequence, TimeSpan.FromSeconds(15), provider.Group))
                .ShouldBeTrue();
            publishedIds[provider] = clientId;
        }

        var listed = await SignInRig.ProvidersAsync(client);
        listed.ShouldContain(SignInProvider.Google.Name);
        listed.ShouldContain(SignInProvider.Entra.Name);
        foreach (var provider in SignInProvider.All)
        {
            var started = await rig.StartAsync(host, provider);
            started.Status.ShouldBe(HttpStatusCode.Found);
            started.ClientId.ShouldBe(publishedIds[provider]);
        }
    }
}
