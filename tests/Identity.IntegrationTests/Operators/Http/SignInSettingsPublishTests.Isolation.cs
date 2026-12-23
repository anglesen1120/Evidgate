using System.Net;
using System.Text.Json;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The applied sign-in client id and secret status, and a publish leaving the other provider alone.</summary>
public sealed partial class SignInSettingsPublishTests
{
    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Applied_client_id_and_secret_status_follow_deployment_then_revision(string providerName)
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        await using var rig = new SignInRig(world);
        var provider = SignInProvider.Named(providerName);
        using var pairedHost = rig.NewHost();
        using var bareHost = rig.NewHost(deployed: false);
        var pairedActor = await world.SignInOperatorAsync(pairedHost);
        var bareActor = await world.SignInOperatorAsync(bareHost);

        var bare = await SettingsApi.ViewAsync(bareActor, provider.Group);
        var paired = await SettingsApi.ViewAsync(pairedActor, provider.Group);

        bare.Status.ShouldBe(HttpStatusCode.OK, bare.Body);
        paired.Status.ShouldBe(HttpStatusCode.OK, paired.Body);
        bare.Fields.GetProperty(SignInSettings.ClientId).GetString().ShouldBe(string.Empty);
        AssertApplied(bare.Json, string.Empty, "deployment");
        AssertSecret(bare.Json, configured: false, rotated: false);
        paired.Fields.GetProperty(SignInSettings.ClientId).GetString().ShouldBe(
            string.Empty, "the stored baseline was bootstrapped on the host with no pair");
        AssertApplied(paired.Json, provider.DeployedClientId, "deployment");
        AssertSecret(paired.Json, configured: true, rotated: false);

        var clientId = provider.NewClientId("applied");
        var secret = SignInProvider.NewSecret("applied");
        rig.Endpoint.Accept(clientId, secret);
        var published = await SettingsApi.PublishAsync(
            pairedActor, paired.ETag, SignInScenario.Json(clientId, secret), provider.Group);

        published.Status.ShouldBe(HttpStatusCode.OK, published.Body);
        AssertApplied(published.Json, clientId, "revision");
        AssertSecret(published.Json, configured: true, rotated: true);
        var fromBare = await SettingsApi.ViewAsync(bareActor, provider.Group);
        fromBare.Status.ShouldBe(HttpStatusCode.OK, fromBare.Body);
        AssertApplied(fromBare.Json, clientId, "revision");
        AssertSecret(fromBare.Json, configured: true, rotated: true);
    }

    [Fact]
    public async Task Publishing_one_provider_leaves_the_other_group_revision_and_operator_sign_in_unchanged()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        await using var rig = new SignInRig(world);
        using var host = rig.NewHost();
        var actor = await world.SignInOperatorAsync(host);
        await rig.EnrollAsync(host, SignInProvider.Google);
        await rig.EnrollAsync(host, SignInProvider.Entra);
        var google = await SettingsApi.ViewAsync(actor, SignInProvider.Google.Group);
        var entraBefore = await SettingsApi.ViewAsync(actor, SignInProvider.Entra.Group);
        var entraStateBefore = await SettingsDb.StateAsync(world.Database, SignInProvider.Entra.Group);
        var sessionsBefore = await SettingsDb.ScalarAsync<long>(
            world.Database, "select count(*) from public.platform_operator_session where revoked_at is null");
        var clientId = SignInProvider.Google.NewClientId("isolated");
        var secret = SignInProvider.NewSecret("isolated");
        rig.Endpoint.Accept(clientId, secret);

        var published = await SettingsApi.PublishAsync(
            actor, google.ETag, SignInScenario.Json(clientId, secret), SignInProvider.Google.Group);

        published.Status.ShouldBe(HttpStatusCode.OK, published.Body);
        var entraAfter = await SettingsApi.ViewAsync(actor, SignInProvider.Entra.Group);
        entraAfter.Status.ShouldBe(HttpStatusCode.OK, entraAfter.Body);
        entraAfter.Body.ShouldBe(entraBefore.Body);
        JsonElement.DeepEquals(
            entraAfter.Json.GetProperty("fields"), entraBefore.Json.GetProperty("fields")).ShouldBeTrue();
        (await SettingsDb.StateAsync(world.Database, SignInProvider.Entra.Group)).ShouldBe(entraStateBefore);
        (await SettingsDb.ScalarAsync<long>(
                world.Database, "select count(*) from public.platform_operator_session where revoked_at is null"))
            .ShouldBe(sessionsBefore);
        var entraLogin = await rig.LoginAsync(host, SignInProvider.Entra);
        entraLogin.Start.ClientId.ShouldBe(SignInProvider.Entra.DeployedClientId);
        entraLogin.Answer.Exchange!.Secret.ShouldBe(SignInProvider.Entra.DeployedClientSecret);
    }

    private static void AssertApplied(JsonElement document, string value, string source)
    {
        var applied = document.GetProperty("applied").GetProperty(SignInSettings.ClientId);
        applied.GetProperty("value").GetString().ShouldBe(value);
        applied.GetProperty("source").GetString().ShouldBe(source);
    }

    private static void AssertSecret(JsonElement document, bool configured, bool rotated)
    {
        var secret = document.GetProperty("secrets").GetProperty(SignInSettings.ClientSecret);
        secret.GetProperty("configured").GetBoolean().ShouldBe(configured);
        (secret.GetProperty("rotated_at").ValueKind == JsonValueKind.Null).ShouldBe(!rotated);
    }
}
