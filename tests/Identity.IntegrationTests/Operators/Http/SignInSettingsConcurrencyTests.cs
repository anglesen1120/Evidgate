using System.Net;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Two operators publishing from the same revision: one wins, the other gets 412 and its secret is never used.</summary>
[Trait("Category", "Docker")]
public sealed class SignInSettingsConcurrencyTests(DatabaseFixture fixture)
{
    [Theory]
    [InlineData("google")]
    [InlineData("entra")]
    public async Task Two_concurrent_publishes_let_one_win_and_retire_the_losing_secret(string providerName)
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        await using var rig = new SignInRig(world);
        var provider = SignInProvider.Named(providerName);
        using var host = rig.NewHost(deployed: false);
        var actorOne = await world.SignInOperatorAsync(host);
        var actorTwo = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actorOne, provider.Group);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var idOne = provider.NewClientId("one");
        var secretOne = SignInProvider.NewSecret("one");
        var idTwo = provider.NewClientId("two");
        var secretTwo = SignInProvider.NewSecret("two");

        var race = await RaceAsync(rig, actorOne, actorTwo, provider, baseline.ETag, idOne, secretOne, idTwo, secretTwo);
        race.Winner.ETag.ShouldBe($"\"{race.Winner.RevisionId:D}\"");
        race.Loser.ErrorCode.ShouldBe("precondition_failed");
        race.Loser.ETag.ShouldBe(race.Winner.ETag);
        race.Loser.Body.ShouldContain(race.Winner.RevisionId.ToString("D"));
        (await SettingsDb.CurrentRevisionAsync(world.Database, provider.Group)).ShouldBe(race.Winner.RevisionId);
        var view = await SettingsApi.ViewAsync(actorOne, provider.Group);
        view.Fields.GetProperty(SignInSettings.ClientId).GetString().ShouldBe(race.WinId);
        (await SettingsConsumer.ReadFreshSecretAsync(host, SignInSettings.ClientSecret, provider.Group))
            .ShouldBe(race.WinSecret);
        var staged = await SettingsDb.ScalarAsync<Guid>(
            world.Database,
            "select id from public.platform_secret_version where group_name = @group and state = 'staged'",
            ("group", provider.Group));
        (await SettingsDb.SecretStateAsync(world.Database, staged)).ShouldBe("staged");

        await AssertWinnerUsedAsync(rig, host, provider, race);
        await RetireLoserAsync(world, host, provider, race, staged);
    }

    private static async Task<RaceOutcome> RaceAsync(
        SignInRig rig,
        SettingsActor actorOne,
        SettingsActor actorTwo,
        SignInProvider provider,
        string? baselineEtag,
        string idOne,
        string secretOne,
        string idTwo,
        string secretTwo)
    {
        rig.Endpoint.Accept(idOne, secretOne);
        rig.Endpoint.Accept(idTwo, secretTwo);
        var arrived = 0;
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Endpoint.Override = async (call, cancellationToken) =>
        {
            if (call.Secret == secretOne || call.Secret == secretTwo)
            {
                if (Interlocked.Increment(ref arrived) == 2)
                {
                    both.TrySetResult();
                }

                await both.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
                return null;
            }

            return null;
        };
        var firstTask = SettingsApi.PublishAsync(
            actorOne, baselineEtag, SignInScenario.Json(idOne, secretOne), provider.Group);
        var secondTask = SettingsApi.PublishAsync(
            actorTwo, baselineEtag, SignInScenario.Json(idTwo, secretTwo), provider.Group);
        var answers = await Task.WhenAll(firstTask, secondTask);
        var winner = answers.Single(answer => answer.Status == HttpStatusCode.OK);
        var loser = answers.Single(answer => answer.Status == HttpStatusCode.PreconditionFailed);
        var winnerFirst = ReferenceEquals(answers[0], winner);
        return new RaceOutcome(
            winner,
            loser,
            winnerFirst ? idOne : idTwo,
            winnerFirst ? secretOne : secretTwo,
            winnerFirst ? idTwo : idOne,
            winnerFirst ? secretTwo : secretOne);
    }

    private static async Task AssertWinnerUsedAsync(
        SignInRig rig,
        OperatorHttpTestHost host,
        SignInProvider provider,
        RaceOutcome race)
    {
        var callsAfterRace = rig.Endpoint.Calls.Count;
        await rig.EnrollAsync(host, provider);
        var login = await rig.LoginAsync(host, provider);
        login.Answer.Status.ShouldBe(HttpStatusCode.Found, login.Answer.Body);
        login.Answer.Exchange!.ClientId.ShouldBe(race.WinId);
        login.Answer.Exchange.Secret.ShouldBe(race.WinSecret);
        rig.Endpoint.Calls.Skip(callsAfterRace)
            .ShouldAllBe(call => call.ClientId != race.LoseId && call.Secret != race.LoseSecret);
    }

    private static async Task RetireLoserAsync(
        SettingsWorld world,
        OperatorHttpTestHost host,
        SignInProvider provider,
        RaceOutcome race,
        Guid staged)
    {
        await SettingsDb.ExecuteAsync(
            world.Database,
            """
            update public.platform_secret_version set created_at = now() - interval '2 hours'
            where group_name = @group;
            update public.platform_secret_version set superseded_at = now() - interval '2 hours'
            where group_name = @group and state = 'superseded';
            """,
            ("group", provider.Group));
        await SettingsRetire.RunAsync(world.Database);
        (await SettingsDb.SecretStateAsync(world.Database, staged)).ShouldBe("retired");
        (await SettingsConsumer.Of(host).ReadSecretVersionAsync(
            provider.Group, SignInSettings.ClientSecret, staged, TestContext.Current.CancellationToken))
            .ShouldBeNull();
        (await SettingsConsumer.ReadFreshSecretAsync(host, SignInSettings.ClientSecret, provider.Group))
            .ShouldBe(race.WinSecret);
    }

    private sealed record RaceOutcome(
        SettingsAnswer Winner,
        SettingsAnswer Loser,
        string WinId,
        string WinSecret,
        string LoseId,
        string LoseSecret);
}
