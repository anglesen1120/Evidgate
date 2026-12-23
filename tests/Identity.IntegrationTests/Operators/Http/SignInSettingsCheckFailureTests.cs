using System.Net;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Google;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Every refused check, stale tag and failed audit leaves the active pair in force and the old login working.</summary>
[Trait("Category", "Docker")]
public sealed class SignInSettingsCheckFailureTests(DatabaseFixture fixture)
{
    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Wrong_client_secret_is_refused_as_client_rejected_and_leaves_the_active_pair(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var (activeId, activeSecret) = await EstablishAsync(scenario);
        var before = await scenario.StateAsync();
        var candidateId = scenario.Provider.NewClientId("wrong");
        var candidateSecret = SignInProvider.NewSecret("wrong");
        scenario.Rig.Endpoint.Accept(candidateId, SignInProvider.NewSecret("other"));

        var refused = await scenario.PublishAsync(
            (await scenario.ViewAsync()).ETag, candidateId, candidateSecret);

        AssertRefused(refused, "client_rejected");
        (await scenario.StateAsync()).ShouldBe(before);
        await scenario.AssertLoginUsesAsync(activeId, activeSecret);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Inconclusive_proposed_pair_answer_is_refused_as_not_verified(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var (activeId, activeSecret) = await EstablishAsync(scenario);
        var before = await scenario.StateAsync();
        var candidateId = scenario.Provider.NewClientId("inconclusive");
        var candidateSecret = SignInProvider.NewSecret("inconclusive");
        scenario.Rig.Endpoint.Accept(candidateId, candidateSecret);
        scenario.Rig.Endpoint.Override = (call, _) => Task.FromResult<HttpResponseMessage?>(
            call.ClientId == candidateId && call.Secret == candidateSecret
                ? GoogleTestHttpHandler.Json("""{"error":"invalid_request"}""", HttpStatusCode.BadRequest)
                : null);

        var refused = await scenario.PublishAsync(
            (await scenario.ViewAsync()).ETag, candidateId, candidateSecret);

        AssertRefused(refused, "not_verified");
        (await scenario.StateAsync()).ShouldBe(before);
        await scenario.AssertLoginUsesAsync(activeId, activeSecret);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Control_that_does_not_answer_invalid_client_is_refused_as_not_verified(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var (activeId, activeSecret) = await EstablishAsync(scenario);
        var before = await scenario.StateAsync();
        var candidateId = scenario.Provider.NewClientId("control");
        var candidateSecret = SignInProvider.NewSecret("control");
        scenario.Rig.Endpoint.Accept(candidateId, candidateSecret);
        scenario.Rig.Endpoint.Override = (call, _) => Task.FromResult<HttpResponseMessage?>(
            call.ClientId == candidateId && call.Secret != candidateSecret
                ? GoogleTestHttpHandler.Json("""{"error":"invalid_request"}""", HttpStatusCode.BadRequest)
                : null);

        var refused = await scenario.PublishAsync(
            (await scenario.ViewAsync()).ETag, candidateId, candidateSecret);

        AssertRefused(refused, "not_verified");
        scenario.Rig.Endpoint.Calls.Count(call => call.ClientId == candidateId).ShouldBe(2);
        (await scenario.StateAsync()).ShouldBe(before);
        await scenario.AssertLoginUsesAsync(activeId, activeSecret);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Timed_out_check_is_refused_as_validation_timeout_and_leaves_the_active_pair(string providerName)
    {
        var provider = SignInProvider.Named(providerName);
        await using var scenario = await SignInScenario.CreateAsync(
            fixture,
            providerName,
            new Dictionary<string, string?>(StringComparer.Ordinal) { [provider.HttpTimeoutConfigKey] = "1" });
        var (activeId, activeSecret) = await EstablishAsync(scenario);
        var before = await scenario.StateAsync();
        var candidateId = provider.NewClientId("slow");
        var candidateSecret = SignInProvider.NewSecret("slow");
        scenario.Rig.Endpoint.Accept(candidateId, candidateSecret);
        scenario.Rig.Endpoint.Override = async (call, cancellationToken) =>
        {
            if (call.ClientId == candidateId && call.Secret == candidateSecret)
            {
                await Task.Delay(TimeSpan.FromMinutes(5), cancellationToken);
            }

            return null;
        };

        var refused = await scenario.PublishAsync(
            (await scenario.ViewAsync()).ETag, candidateId, candidateSecret);

        AssertRefused(refused, "validation_timeout");
        (await scenario.StateAsync()).ShouldBe(before);
        await scenario.AssertLoginUsesAsync(activeId, activeSecret);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Stale_etag_is_refused_with_412_and_the_active_pair_stays(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        await EstablishAsync(scenario);
        var staleTag = (await scenario.ViewAsync()).ETag;
        var secondId = provider.NewClientId("second");
        var secondSecret = SignInProvider.NewSecret("second");
        var second = await scenario.PublishPairAsync(secondId, secondSecret);
        var before = await scenario.StateAsync();
        var callsBefore = scenario.Rig.Endpoint.Calls.Count;
        var thirdId = provider.NewClientId("third");
        var thirdSecret = SignInProvider.NewSecret("third");

        var refused = await scenario.PublishAsync(staleTag, thirdId, thirdSecret);

        refused.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        refused.ErrorCode.ShouldBe("precondition_failed");
        refused.ETag.ShouldBe($"\"{second.RevisionId:D}\"");
        refused.Body.ShouldContain(second.RevisionId.ToString("D"));
        scenario.Rig.Endpoint.Calls.Count.ShouldBe(callsBefore);
        (await scenario.StateAsync()).ShouldBe(before);
        await scenario.AssertLoginUsesAsync(secondId, secondSecret);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Injected_audit_failure_leaves_the_active_pair_and_never_the_candidate(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        var (activeId, activeSecret) = await EstablishAsync(scenario);
        var beforeRevision = await SettingsDb.CurrentRevisionAsync(scenario.Database, provider.Group);
        var beforeAudits = await SettingsDb.AuditCountAsync(scenario.Database, provider.Group, "platform_setting.publish");
        var candidateId = provider.NewClientId("audit");
        var candidateSecret = SignInProvider.NewSecret("audit");
        scenario.Rig.Endpoint.Accept(candidateId, candidateSecret);

        try
        {
            await SettingsFaults.InjectAuditFailureAsync(scenario.Host, provider.Group);
            var failed = await scenario.PublishAsync(
                (await scenario.ViewAsync()).ETag, candidateId, candidateSecret);

            ((int)failed.Status).ShouldBeGreaterThanOrEqualTo(500);
            (await SettingsDb.CurrentRevisionAsync(scenario.Database, provider.Group)).ShouldBe(beforeRevision);
            (await SettingsDb.AuditCountAsync(scenario.Database, provider.Group, "platform_setting.publish"))
                .ShouldBe(beforeAudits);
            (await SettingsConsumer.ReadFreshSecretAsync(
                scenario.Host, SignInSettings.ClientSecret, provider.Group)).ShouldBe(activeSecret);
            await scenario.AssertLoginUsesAsync(activeId, activeSecret);
        }
        finally
        {
            await SettingsFaults.RemoveAsync(scenario.Host);
        }

        var retried = await scenario.PublishAsync((await scenario.ViewAsync()).ETag, candidateId, candidateSecret);
        retried.Status.ShouldBe(HttpStatusCode.OK, retried.Body);
        await scenario.AssertLoginUsesAsync(candidateId, candidateSecret);
    }

    private static async Task<(string ClientId, string Secret)> EstablishAsync(SignInScenario scenario)
    {
        var clientId = scenario.Provider.NewClientId("active");
        var secret = SignInProvider.NewSecret("active");
        await scenario.PublishPairAsync(clientId, secret);
        await scenario.EnrollAsync();
        await scenario.AssertLoginUsesAsync(clientId, secret);
        return (clientId, secret);
    }

    private static void AssertRefused(SettingsAnswer refused, string reason)
    {
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.Body);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/secrets/" + SignInSettings.ClientSecret);
        AiSettingsHttp.ProblemReason(refused).ShouldBe(reason);
    }
}
