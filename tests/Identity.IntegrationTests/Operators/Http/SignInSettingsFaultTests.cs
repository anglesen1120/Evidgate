using System.Net;
using Evidgate.Testing;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Faults around a published sign-in client: an unreadable secret and the drift warning.</summary>
[Trait("Category", "Docker")]
public sealed class SignInSettingsFaultTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Published_secret_that_cannot_be_opened_is_an_outage_not_a_start_again(string providerName)
    {
        await using var scenario = await SignInScenario.CreateAsync(fixture, providerName);
        var provider = scenario.Provider;
        await scenario.PublishPairAsync(provider.NewClientId("sealed"), SignInProvider.NewSecret("sealed"));
        await scenario.EnrollAsync();
        var started = await scenario.Rig.StartAsync(scenario.Host, provider);
        started.Status.ShouldBe(HttpStatusCode.Found);
        var sessionsBefore = await scenario.SessionCountAsync();
        await SealWithGarbageAsync(scenario, provider.Group);

        var answer = await scenario.Rig.CompleteAsync(scenario.Host, provider, started);

        answer.Status.ShouldBe(HttpStatusCode.ServiceUnavailable, answer.Body);
        answer.ErrorCode.ShouldBe("unavailable");
        answer.Exchange.ShouldBeNull();
        answer.SessionCookie.ShouldBeNull();
        (await scenario.SessionCountAsync()).ShouldBe(sessionsBefore);
    }

    [Fact]
    public async Task A_deployment_client_changed_before_the_first_publish_is_not_reported_as_ignored()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        await using var rig = new SignInRig(world);
        var provider = SignInProvider.Google;
        var primary = rig.NewHost(extra: new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [PlatformSettingsGroups.LimitKey] = "111",
        });
        var actor = await world.SignInOperatorAsync(primary);
        (await SettingsApi.ViewAsync(actor, provider.Group)).Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsApi.ViewAsync(actor)).Status.ShouldBe(HttpStatusCode.OK);
        var logs = new CapturingLoggerProvider();

        var restarted = rig.NewHost(
            listen: false,
            poll: TimeSpan.FromHours(1),
            logs: logs,
            extra: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [PlatformSettingsGroups.LimitKey] = "222",
                [provider.ClientIdConfigKey] = provider.NewClientId("redeployed"),
            });
        _ = restarted.Services;

        bool Warns(string key) => logs.Entries.Any(entry =>
            entry.Category.EndsWith("PlatformSettingsReader", StringComparison.Ordinal)
            && entry.Level == LogLevel.Warning
            && entry.Message.Contains(key, StringComparison.Ordinal));

        // The other group's warning shows the startup report ran; the pause covers groups checked after it.
        (await SettingsDb.WaitUntilAsync(() => Warns(PlatformSettingsGroups.LimitKey), TimeSpan.FromSeconds(15)))
            .ShouldBeTrue();
        await Task.Delay(TimeSpan.FromSeconds(1), Token);
        Warns(provider.ClientIdConfigKey).ShouldBeFalse();
    }

    // The append-only guard forbids replacing ciphertext, so it is lifted for this one damaged row.
    private static async Task SealWithGarbageAsync(SignInScenario scenario, string group)
    {
        await using var connection = await SettingsDb.OwnerConnectionAsync(scenario.Database);
        await using var command = new NpgsqlCommand(
            "alter table public.platform_secret_version disable trigger platform_secret_version_guard; "
            + "update public.platform_secret_version set ciphertext = '\\x00'::bytea "
            + "where group_name = @group and state = 'active'; "
            + "alter table public.platform_secret_version enable trigger platform_secret_version_guard",
            connection);
        command.Parameters.AddWithValue("group", group);
        await command.ExecuteNonQueryAsync(Token);
    }
}
