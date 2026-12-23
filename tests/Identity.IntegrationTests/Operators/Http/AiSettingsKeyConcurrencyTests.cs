using System.Net;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Concurrent key candidates, the unlocked key-check request and the first setup publish.</summary>
[Trait("Category", "Docker")]
public sealed class AiSettingsKeyConcurrencyTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Two_concurrent_candidates_let_exactly_one_win_and_never_activate_or_use_the_loser()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var candidateOne = AiSettingsDefaults.Marker("one");
        var candidateTwo = AiSettingsDefaults.Marker("two");
        var arrived = 0;
        var bothArrived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeProviderHandler
        {
            Responder = async (call, _, cancellationToken) =>
            {
                if (call.IsKeyCheck && (call.Key == candidateOne || call.Key == candidateTwo))
                {
                    if (Interlocked.Increment(ref arrived) == 2)
                    {
                        bothArrived.TrySetResult(true);
                    }
                    await bothArrived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
                    return FakeProviderHandler.KeyCheckOk();
                }
                return FakeProviderHandler.DefaultResponse(call);
            },
        };
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var tenant = await AiSettingsGateway.SeedTenantAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var firstKey = AiSettingsDefaults.Marker("race-first");
        var first = await AiSettingsHttp.PublishAiAsync(
            actor, AiSettingsHttp.SettingsEtag(baseline), AiSettingsDefaults.NewSmall, AiSettingsDefaults.NewLarge, firstKey);
        first.Status.ShouldBe(HttpStatusCode.OK);
        var current = await AiSettingsHttp.ViewAiAsync(actor);
        var etag = AiSettingsHttp.SettingsEtag(current);
        var firstTask = AiSettingsHttp.PublishAiAsync(actor, etag, AiSettingsDefaults.NewSmall, AiSettingsDefaults.NewLarge, candidateOne);
        var secondTask = AiSettingsHttp.PublishAiAsync(actor, etag, AiSettingsDefaults.NewSmall, AiSettingsDefaults.NewLarge, candidateTwo);
        var answers = await Task.WhenAll(firstTask, secondTask);
        answers.Count(answer => answer.Status == HttpStatusCode.OK).ShouldBe(1);
        answers.Count(answer => answer.Status == HttpStatusCode.PreconditionFailed).ShouldBe(1);
        var winnerIndex = Array.FindIndex(answers, answer => answer.Status == HttpStatusCode.OK);
        var winnerKey = winnerIndex == 0 ? candidateOne : candidateTwo;
        var loserKey = winnerIndex == 0 ? candidateTwo : candidateOne;
        (await SettingsConsumer.ReadFreshSecretAsync(
            host, AiSettingsContract.ProviderKey, AiSettingsContract.Group)).ShouldBe(winnerKey);
        (await AiSettingsDb.SecretStatesAsync(world.Database)).ShouldBe("active:1,staged:1,superseded:1");
        var active = await SettingsDb.CurrentRevisionAsync(world.Database, AiSettingsContract.Group);
        var revisionSecret = await SettingsDb.ScalarAsync<Guid>(
            world.Database,
            "select (new_values->'secrets'->>@slot)::uuid from public.platform_setting_revision where id = @id",
            ("slot", AiSettingsContract.ProviderKey),
            ("id", active!.Value));
        revisionSecret.ShouldBe(await AiSettingsDb.ActiveSecretIdAsync(world.Database));
        (await AiSettingsGateway.CheckAccessAsync(host, tenant)).ShouldBeNull();
        var reply = await AiSettingsGateway.InvokeAsync(host, tenant, AiSettingsDefaults.NewSmall);
        reply.Status.ShouldBe(HealingLlmStatuses.Ok);
        handler.GatewayCalls[^1].Key.ShouldBe(winnerKey);
        handler.GatewayCalls.ShouldNotContain(call => call.Key == loserKey || call.Key == firstKey);
    }

    [Fact]
    public async Task Key_check_request_leaves_no_idle_in_transaction_backend_and_current_row_is_lockable()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var probe = new ValidationProbe(world.Database);
        var candidate = AiSettingsDefaults.Marker("probe");
        var handler = new FakeProviderHandler
        {
            Responder = async (call, _, cancellationToken) =>
            {
                if (call.IsKeyCheck && call.Key == candidate)
                {
                    await probe.RunAsync();
                }

                return FakeProviderHandler.DefaultResponse(call);
            },
        };
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);

        var published = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            candidate);

        published.Status.ShouldBe(HttpStatusCode.OK);
        probe.Failures.ShouldBeEmpty();
    }

    [Fact]
    public async Task First_setup_with_provider_and_no_prior_key_publishes_key_and_model_in_one_put()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new FakeProviderHandler();
        var host = world.NewHost(AiSettingsDefaults.HostConfig(
            handler, AiSettingsDefaults.Config(environmentKey: null, small: null, large: null)));
        var actor = await world.SignInOperatorAsync(host);
        var tenant = await AiSettingsGateway.SeedTenantAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        baseline.Json.GetProperty("settings").GetProperty("secrets")
            .GetProperty(AiSettingsContract.ProviderKey).GetProperty("configured").GetBoolean().ShouldBeFalse();
        var before = await AiSettingsGateway.InvokeAsync(host, tenant, AiSettingsDefaults.BaselineSmall);
        before.Refusal.ShouldBe(AuthoringLlmRefusal.ProviderKeyUnavailable);
        handler.GatewayCalls.ShouldBeEmpty();
        var key = AiSettingsDefaults.Marker("first-setup");

        var published = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            key);

        published.Status.ShouldBe(HttpStatusCode.OK);
        published.Fields.GetProperty(AiSettingsContract.SmallModel).GetString().ShouldBe(AiSettingsDefaults.NewSmall);
        published.Fields.GetProperty(AiSettingsContract.LargeModel).GetString().ShouldBe(AiSettingsDefaults.NewLarge);
        published.Json.GetProperty("secrets").GetProperty(AiSettingsContract.ProviderKey)
            .GetProperty("configured").GetBoolean().ShouldBeTrue();
        handler.KeyChecks.Where(call => call.Key == key).ShouldHaveSingleItem().Model
            .ShouldBe(AiSettingsDefaults.NewSmall);
        var reply = await AiSettingsGateway.InvokeAdmittedAsync(host, tenant, AiSettingsDefaults.NewSmall);
        reply.Status.ShouldBe(HealingLlmStatuses.Ok);
        handler.GatewayCalls[^1].Key.ShouldBe(key);
    }

    private sealed class ValidationProbe(DatabaseFixture database)
    {
        private readonly List<string> _failures = [];

        internal IReadOnlyList<string> Failures => _failures;

        internal async Task RunAsync()
        {
            var token = TestContext.Current.CancellationToken;
            var databaseName = new NpgsqlConnectionStringBuilder(database.OwnerConnectionString).Database!;
            await using var connection = await database.OpenSuperuserAsync(databaseName, token);
            await using (var idle = connection.CreateCommand())
            {
                idle.CommandText =
                    """
                    select count(*) from pg_stat_activity
                     where datname = current_database()
                       and pid <> pg_backend_pid()
                       and state like 'idle in transaction%'
                    """;
                var count = (long)(await idle.ExecuteScalarAsync(token))!;
                if (count != 0)
                {
                    _failures.Add($"idle in transaction backends during key check: {count}");
                }
            }

            await using (var lockRow = connection.CreateCommand())
            {
                lockRow.CommandText =
                    "select revision_id from public.platform_setting_current where group_name = @group for update nowait";
                lockRow.Parameters.AddWithValue("@group", AiSettingsContract.Group);
                try
                {
                    var revision = await lockRow.ExecuteScalarAsync(token);
                    if (revision is null or DBNull)
                    {
                        _failures.Add("no current ai revision row during key check");
                    }
                }
                catch (PostgresException exception)
                {
                    _failures.Add("current ai row was locked during key check: " + exception.SqlState);
                }
            }
        }
    }
}
