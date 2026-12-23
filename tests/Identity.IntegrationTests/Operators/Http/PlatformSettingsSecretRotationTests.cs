using System.Net;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Acceptance 5 and 6: secret rotation across two hosts, no plaintext leak and unused-version retirement.</summary>
[Trait("Category", "Docker")]
public sealed class PlatformSettingsSecretRotationTests(DatabaseFixture fixture)
{
    private const string Group = PlatformSettingsGroups.Default;
    private const string Slot = PlatformSettingsGroups.SecretSlot;

    private static string NewMarker(string label) =>
        "evidgate-synthetic-secret-" + label + "-" + Guid.CreateVersion7().ToString("N");

    private static string SecretPublishJson(string marker, int limit = 30) =>
        SettingsApi.PublishJson(
            limit,
            secrets: new Dictionary<string, string>(StringComparer.Ordinal) { [Slot] = marker });

    [Fact]
    public async Task A_rotated_secret_is_used_by_both_hosts_without_restart_including_the_host_that_missed_the_notice()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var hostA = world.NewHost();
        var hostB = world.NewHost(new SettingsHostConfig
        {
            Listen = false,
            PollInterval = TimeSpan.FromHours(1),
        });
        _ = hostB.Services;
        var actor = await world.SignInOperatorAsync(hostA);
        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        await SettingsConsumer.ReadFreshSecretAsync(hostA);
        await SettingsConsumer.ReadFreshSecretAsync(hostB);
        (await SettingsConsumer.Of(hostB).CurrentAsync(Group, TestContext.Current.CancellationToken))!
            .Sequence.ShouldBe(1);

        var first = NewMarker("one");
        var published = await SettingsApi.PublishAsync(actor, baseline.ETag, SecretPublishJson(first));
        published.Status.ShouldBe(HttpStatusCode.OK);

        (await SettingsConsumer.WaitForAppliedAsync(hostA, 2, TimeSpan.FromSeconds(15))).ShouldBeTrue();
        (await SettingsConsumer.ReadAppliedSecretAsync(hostA)).ShouldBe(first);
        (await SettingsConsumer.Of(hostB).CurrentAsync(Group, TestContext.Current.CancellationToken))!
            .Sequence.ShouldBe(1);
        (await SettingsConsumer.ReadFreshSecretAsync(hostB)).ShouldBe(first);

        var second = NewMarker("two");
        var rotated = await SettingsApi.PublishAsync(actor, published.ETag, SecretPublishJson(second));
        rotated.Status.ShouldBe(HttpStatusCode.OK);

        (await SettingsConsumer.WaitForAppliedAsync(hostA, 3, TimeSpan.FromSeconds(15))).ShouldBeTrue();
        (await SettingsConsumer.ReadAppliedSecretAsync(hostA)).ShouldBe(second);
        (await SettingsConsumer.Of(hostB).CurrentAsync(Group, TestContext.Current.CancellationToken))!
            .Sequence.ShouldBe(2);
        (await SettingsConsumer.ReadFreshSecretAsync(hostB)).ShouldBe(second);
    }

    [Fact]
    public async Task The_synthetic_secret_marker_is_absent_from_tables_responses_history_audit_logs_traces_and_metrics()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var logsA = new CapturingLoggerProvider();
        var logsB = new CapturingLoggerProvider();
        var hostA = world.NewHost(new SettingsHostConfig { Logs = logsA });
        var hostB = world.NewHost(new SettingsHostConfig
        {
            Logs = logsB,
            Listen = false,
            PollInterval = TimeSpan.FromHours(1),
        });
        _ = hostB.Services;
        var actor = await world.SignInOperatorAsync(hostA);
        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var marker = NewMarker("leak-scan");

        using var telemetry = new TelemetryCapture();
        var published = await SettingsApi.PublishAsync(actor, baseline.ETag, SecretPublishJson(marker));
        published.Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsConsumer.ReadFreshSecretAsync(hostA)).ShouldBe(marker);
        (await SettingsConsumer.ReadFreshSecretAsync(hostB)).ShouldBe(marker);
        var view = await SettingsApi.ViewAsync(actor);
        view.Status.ShouldBe(HttpStatusCode.OK);
        view.Json.GetProperty("secrets").GetProperty(Slot).GetProperty("configured").GetBoolean().ShouldBeTrue();
        var history = await SettingsApi.HistoryAsync(actor, limit: 50);
        history.Status.ShouldBe(HttpStatusCode.OK);

        new[] { baseline.Body, published.Body, view.Body, history.Body }
            .ShouldAllBe(body => !body.Contains(marker, StringComparison.Ordinal));
        (await SettingsScan.ScanForMarkerAsync(world.Database, marker)).ShouldBe(0);
        logsA.Entries.Concat(logsB.Entries)
            .SelectMany(entry => entry.Texts)
            .ShouldAllBe(text => !text.Contains(marker, StringComparison.Ordinal));
        telemetry.Texts.ShouldAllBe(text => !text.Contains(marker, StringComparison.Ordinal));
        var counts = await SettingsScan.SuperuserCountsAsync(
            world.Database,
            """
            select count(*) filter (where ciphertext is not null)
              from public.platform_secret_version
             where group_name = @group and slot = @slot and state = 'active'
            """,
            ("group", Group), ("slot", Slot));
        counts.ShouldBe([1L]);
    }

    [Fact]
    public async Task A_stale_secret_rotation_is_refused_and_keeps_the_active_version_on_both_hosts()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var first = NewMarker("active");
        var published = await SettingsApi.PublishAsync(actor, baseline.ETag, SecretPublishJson(first));
        published.Status.ShouldBe(HttpStatusCode.OK);
        var activeBefore = await ActiveVersionAsync(world.Database);
        var stateBefore = await SettingsDb.StateAsync(world.Database);

        var stale = await SettingsApi.PublishAsync(actor, baseline.ETag, SecretPublishJson(NewMarker("stale"), 31));
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        stale.ErrorCode.ShouldBe("precondition_failed");
        (await SettingsDb.StateAsync(world.Database)).ShouldBe(stateBefore);
        (await ActiveVersionAsync(world.Database)).ShouldBe(activeBefore);
        (await SettingsConsumer.ReadFreshSecretAsync(host)).ShouldBe(first);
    }

    [Fact]
    public async Task Retire_erases_unused_versions_and_never_the_active_one()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var setup = world.NewHost();
        var setupActor = await world.SignInOperatorAsync(setup);
        var baseline = await SettingsApi.ViewAsync(setupActor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var first = NewMarker("first");
        var published = await SettingsApi.PublishAsync(setupActor, baseline.ETag, SecretPublishJson(first));
        published.Status.ShouldBe(HttpStatusCode.OK);

        var barrier = new ArrivalBarrier(2);
        var checker = barrier.CheckAsync();
        var hostOne = world.NewHost(new SettingsHostConfig { Check = checker });
        var hostTwo = world.NewHost(new SettingsHostConfig { Check = checker });
        var actorOne = await world.SignInOperatorAsync(hostOne);
        var actorTwo = await world.SignInOperatorAsync(hostTwo);
        var second = NewMarker("winner-or-staged");
        var third = NewMarker("winner-or-staged");
        var firstTask = SettingsApi.PublishAsync(actorOne, published.ETag, SecretPublishJson(second, 31));
        var secondTask = SettingsApi.PublishAsync(actorTwo, published.ETag, SecretPublishJson(third, 32));
        var answers = await Task.WhenAll(firstTask, secondTask);
        var winner = answers.Single(answer => answer.Status == HttpStatusCode.OK);
        var loser = answers.Single(answer => answer.Status == HttpStatusCode.PreconditionFailed);
        loser.ErrorCode.ShouldBe("precondition_failed");
        var expectedActive = answers[0].Status == HttpStatusCode.OK ? second : third;
        (await SettingsConsumer.ReadFreshSecretAsync(setup)).ShouldBe(expectedActive);
        winner.Status.ShouldBe(HttpStatusCode.OK);

        var before = await VersionCountsAsync(world.Database);
        before.ShouldBe([1L, 1L, 1L, 0L]);
        await AgeUnusedVersionsAsync(world);
        var activeBefore = await ActiveVersionAsync(world.Database);

        await SettingsRetire.RunAsync(world.Database);

        (await VersionCountsAsync(world.Database)).ShouldBe([1L, 0L, 0L, 2L]);
        (await ActiveVersionAsync(world.Database)).ShouldBe(activeBefore);
        (await SettingsScan.SuperuserCountsAsync(
            world.Database,
            """
            select count(*) filter (where state = 'active' and ciphertext is not null)
              from public.platform_secret_version where group_name = @group
            """,
            ("group", Group))).ShouldBe([1L]);
        (await SettingsConsumer.ReadFreshSecretAsync(setup)).ShouldBe(expectedActive);
    }

    private static Task<Guid> ActiveVersionAsync(DatabaseFixture database) =>
        SettingsDb.ScalarAsync<Guid>(
            database,
            "select id from public.platform_secret_version where group_name = @group and slot = @slot and state = 'active'",
            ("group", Group), ("slot", Slot));

    private static Task<long[]> VersionCountsAsync(DatabaseFixture database) =>
        SettingsScan.SuperuserCountsAsync(
            database,
            """
            select count(*) filter (where state = 'active'),
                   count(*) filter (where state = 'superseded'),
                   count(*) filter (where state = 'staged'),
                   count(*) filter (where state = 'retired')
              from public.platform_secret_version
             where group_name = @group
            """,
            ("group", Group));

    private static Task AgeUnusedVersionsAsync(SettingsWorld world) =>
        SettingsDb.ExecuteAsync(
            world.Database,
            """
            update public.platform_secret_version
               set created_at = now() - interval '2 hours'
             where group_name = @group;
            update public.platform_secret_version
               set superseded_at = now() - interval '2 hours'
             where group_name = @group and state = 'superseded';
            """,
            ("group", Group));
}
