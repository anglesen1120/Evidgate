using System.Net;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// QA boundary cases of a sign-in settings publish: the limits of the client id and secret, whitespace
/// and control shapes of the client id, a missing client id, and a publish that omits the secret.
/// </summary>
[Trait("Category", "Docker")]
public sealed class SignInSettingsQaBoundaryTests(DatabaseFixture fixture)
{
    private const int MaxClientIdLength = 256;
    private const int MaxClientSecretLength = 4096;

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Client_id_at_the_maximum_length_is_accepted_and_one_character_more_is_refused(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        var maxId = new string('k', MaxClientIdLength);
        var maxSecret = SignInProvider.NewSecret("max-id");

        var published = await scenario.PublishPairAsync(maxId, maxSecret);
        published.Fields.GetProperty(SignInSettings.ClientId).GetString().ShouldBe(maxId);
        await scenario.EnrollAsync();
        await scenario.AssertLoginUsesAsync(maxId, maxSecret);

        var before = await scenario.StateAsync();
        var callsBefore = scenario.Rig.Endpoint.Calls.Count;
        var tooLong = new string('k', MaxClientIdLength + 1);
        var refused = await scenario.PublishAsync(
            (await scenario.ViewAsync()).ETag, tooLong, SignInProvider.NewSecret("over-id"));

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.Body);
        refused.ErrorCode.ShouldBe("request_invalid");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/fields/" + SignInSettings.ClientId);
        AiSettingsHttp.ProblemReason(refused).ShouldBe("too_long");
        (await scenario.StateAsync()).ShouldBe(before);
        scenario.Rig.Endpoint.Calls.Count.ShouldBe(callsBefore);
        await scenario.AssertLoginUsesAsync(maxId, maxSecret);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Client_id_with_whitespace_is_refused_before_the_provider_is_called(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        await scenario.EnrollAsync();
        var id = provider.NewClientId("spaced");
        var candidates = new[] { " " + id, id + " ", id.Insert(id.Length / 2, " "), id + "\t" };

        foreach (var candidate in candidates)
        {
            // The view comes first: the group's first read stores its baseline revision.
            var etag = (await scenario.ViewAsync()).ETag;
            var before = await scenario.StateAsync();
            var callsBefore = scenario.Rig.Endpoint.Calls.Count;
            var refused = await scenario.PublishAsync(etag, candidate, SignInProvider.NewSecret("spaced"));

            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.Body);
            refused.ErrorCode.ShouldBe("settings_check_failed");
            AiSettingsHttp.ProblemPath(refused).ShouldBe("/fields/" + SignInSettings.ClientId);
            AiSettingsHttp.ProblemReason(refused).ShouldBe("invalid");
            (await scenario.StateAsync()).ShouldBe(before);
            scenario.Rig.Endpoint.Calls.Count.ShouldBe(callsBefore);
        }

        await scenario.AssertLoginUsesAsync(provider.DeployedClientId, provider.DeployedClientSecret);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Publish_without_a_client_id_is_refused_and_stages_no_secret(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        await scenario.EnrollAsync();
        var baseline = await scenario.ViewAsync();
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await scenario.StateAsync();
        var callsBefore = scenario.Rig.Endpoint.Calls.Count;
        var json = SettingsApi.PublishJson(
            "{}",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [SignInSettings.ClientSecret] = SignInProvider.NewSecret("orphan"),
            });

        var refused = await SettingsApi.PublishAsync(scenario.Actor, baseline.ETag, json, provider.Group);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.Body);
        refused.ErrorCode.ShouldBe("request_invalid");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/fields/" + SignInSettings.ClientId);
        AiSettingsHttp.ProblemReason(refused).ShouldBe("required");
        (await scenario.StateAsync()).ShouldBe(before);
        scenario.Rig.Endpoint.Calls.Count.ShouldBe(callsBefore);
        await scenario.AssertLoginUsesAsync(provider.DeployedClientId, provider.DeployedClientSecret);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Omitted_secret_with_the_unchanged_client_id_keeps_the_version_and_skips_the_provider(
        string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        var id = provider.NewClientId("stable");
        var secret = SignInProvider.NewSecret("stable");
        await scenario.PublishPairAsync(id, secret);
        await scenario.EnrollAsync();
        await scenario.AssertLoginUsesAsync(id, secret);

        var before = await scenario.StateAsync();
        var callsBefore = scenario.Rig.Endpoint.Calls.Count;
        var unchanged = await scenario.PublishAsync((await scenario.ViewAsync()).ETag, id);

        unchanged.Status.ShouldBe(HttpStatusCode.OK, unchanged.Body);
        unchanged.Fields.GetProperty(SignInSettings.ClientId).GetString().ShouldBe(id);
        var after = await scenario.StateAsync();
        after.Revisions.ShouldBe(before.Revisions + 1);
        after.Secrets.ShouldBe(before.Secrets);
        after.CurrentRevision.ShouldNotBe(before.CurrentRevision);
        scenario.Rig.Endpoint.Calls.Count.ShouldBe(callsBefore);
        (await SettingsConsumer.ReadFreshSecretAsync(
            scenario.Host, SignInSettings.ClientSecret, provider.Group)).ShouldBe(secret);
        await scenario.AssertLoginUsesAsync(id, secret);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Omitted_secret_with_the_deployment_client_id_before_the_first_publish_is_refused_as_required(
        string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        await scenario.EnrollAsync();
        var baseline = await scenario.ViewAsync();
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        baseline.Fields.GetProperty(SignInSettings.ClientId).GetString().ShouldBe(provider.DeployedClientId);
        var before = await scenario.StateAsync();
        var callsBefore = scenario.Rig.Endpoint.Calls.Count;

        var refused = await scenario.PublishAsync(baseline.ETag, provider.DeployedClientId);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.Body);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/secrets/" + SignInSettings.ClientSecret);
        AiSettingsHttp.ProblemReason(refused).ShouldBe("required");
        (await scenario.StateAsync()).ShouldBe(before);
        scenario.Rig.Endpoint.Calls.Count.ShouldBe(callsBefore);
        await scenario.AssertLoginUsesAsync(provider.DeployedClientId, provider.DeployedClientSecret);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Secret_at_the_maximum_length_is_accepted_and_one_character_more_is_refused(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        var id = provider.NewClientId("max-secret");
        var maxSecret = PaddedSecret("max", MaxClientSecretLength);
        maxSecret.Length.ShouldBe(MaxClientSecretLength);

        await scenario.PublishPairAsync(id, maxSecret);
        await scenario.EnrollAsync();
        await scenario.AssertLoginUsesAsync(id, maxSecret);

        var before = await scenario.StateAsync();
        var callsBefore = scenario.Rig.Endpoint.Calls.Count;
        var overSecret = PaddedSecret("over", MaxClientSecretLength + 1);
        var refused = await scenario.PublishAsync(
            (await scenario.ViewAsync()).ETag, provider.NewClientId("over-secret"), overSecret);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.Body);
        refused.ErrorCode.ShouldBe("request_invalid");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/secrets/" + SignInSettings.ClientSecret);
        AiSettingsHttp.ProblemReason(refused).ShouldBe("out_of_range");
        (await scenario.StateAsync()).ShouldBe(before);
        scenario.Rig.Endpoint.Calls.Count.ShouldBe(callsBefore);
        await scenario.AssertLoginUsesAsync(id, maxSecret);
    }

    private static string PaddedSecret(string label, int length)
    {
        var prefix = "evidgate-synthetic-signin-secret-" + label + "-";
        return prefix + new string('q', length - prefix.Length);
    }
}
