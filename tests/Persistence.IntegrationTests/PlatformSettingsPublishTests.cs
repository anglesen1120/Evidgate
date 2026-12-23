using Npgsql;
using NpgsqlTypes;
using Shouldly;
using Xunit;
using static Persistence.IntegrationTests.PlatformSettingsTestSupport;

namespace Persistence.IntegrationTests;

/// <summary>
/// The publish definer as <c>evidgate_operator_auth</c>: the stale compare answers the winner's
/// revision and changes nothing, a changed secret slot needs a fresh sign-in and a staged version,
/// concurrent publishes from one expected revision let exactly one win, and a failed publish leaves
/// revision, pointer, audit and notice unchanged.
/// </summary>
[Collection(PersistenceSuite.Name)]
[Trait("Category", "Docker")]
public sealed class PlatformSettingsPublishTests
{
    private readonly PostgresPersistenceFixture _fixture;

    public PlatformSettingsPublishTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Publish_ReportsUnknownGroup_AndStaleWithoutAnyChange()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "publish.basic";
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        (await BootstrapAsync(auth, hashes, group, Values())).ShouldBe("created");
        var baseline = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group);

        var unsigned = await PublishAsync(auth, [], group, baseline, Guid.CreateVersion7(), Values("""{"max_lifetime_days":41}"""));
        unsigned.Outcome.ShouldBe("unauthenticated");
        unsigned.RevisionId.ShouldBeNull();

        var unknown = await PublishAsync(auth, hashes, "missing.group", baseline, Guid.CreateVersion7(), Values());
        unknown.Outcome.ShouldBe("unknown_group");
        unknown.RevisionId.ShouldBeNull();

        var stale = await PublishAsync(auth, hashes, group, Guid.CreateVersion7(), Guid.CreateVersion7(), Values("""{"max_lifetime_days":41}"""));
        stale.Outcome.ShouldBe("stale");
        stale.RevisionId.ShouldBe(baseline, "stale answers the winner's revision, not the submitted data");

        (await CountAsync(owner, "public.platform_setting_revision")).ShouldBe(1);
        (await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group)).ShouldBe(baseline);
        (await ScalarAsync<bool>(
                owner, "select new_values = @values from public.platform_setting_revision where id = @id", null,
                ("id", baseline), ("values", Values())))
            .ShouldBeTrue();
        (await CountAsync(owner, "public.platform_setting_notice")).ShouldBe(0);
        (await CountAsync(owner, "public.platform_operator_audit", "action = 'platform_setting.publish'")).ShouldBe(0);
    }

    [Fact]
    public async Task Publish_ChangedSecret_NeedsFreshSignIn_AndUnchangedSecretDoesNot()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "publish.signin";
        const string slot = "token";
        var operatorId = await AddOperatorAsync(owner);
        var fresh = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        var stale = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(20)) };
        (await BootstrapAsync(auth, fresh, group, Values())).ShouldBe("created");
        var baseline = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group);
        var v1 = Guid.CreateVersion7();
        (await StageAsync(auth, fresh, group, slot, v1, Hash())).ShouldBe("staged");
        var rev1 = Guid.CreateVersion7();
        var secrets1 = $$"""{"{{slot}}":"{{v1}}"}""";
        (await PublishAsync(auth, fresh, group, baseline, rev1, Values(secrets: secrets1))).Outcome.ShouldBe("published");

        // The same secret version with a stale sign-in is accepted: nothing changed in the secret slots.
        var rev2 = Guid.CreateVersion7();
        (await PublishAsync(auth, stale, group, rev1, rev2, Values(fieldsJson: """{"max_lifetime_days":44}""", secrets: secrets1)))
            .Outcome.ShouldBe("published");

        // A changed slot with a stale sign-in is refused and leaves the pointer and active version alone.
        var v2 = Guid.CreateVersion7();
        (await StageAsync(auth, fresh, group, slot, v2, Hash())).ShouldBe("staged");
        var refused = await PublishAsync(auth, stale, group, rev2, Guid.CreateVersion7(), Values(secrets: $$"""{"{{slot}}":"{{v2}}"}"""));
        refused.Outcome.ShouldBe("sign_in_required");
        refused.RevisionId.ShouldBe(rev2);
        (await SecretStateAsync(owner, v1)).ShouldBe("active");
        (await SecretStateAsync(owner, v2)).ShouldBe("staged");
        (await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group)).ShouldBe(rev2);
    }

    [Fact]
    public async Task Publish_RefusesUnavailableSecret_AndDroppedSlot()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "publish.unavailable";
        const string slot = "token";
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        (await BootstrapAsync(auth, hashes, group, Values())).ShouldBe("created");
        var baseline = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group);
        var v1 = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, slot, v1, Hash())).ShouldBe("staged");
        var rev1 = Guid.CreateVersion7();
        (await PublishAsync(auth, hashes, group, baseline, rev1, Values(secrets: $$"""{"{{slot}}":"{{v1}}"}""")))
            .Outcome.ShouldBe("published");

        var missing = await PublishAsync(auth, hashes, group, rev1, Guid.CreateVersion7(), Values(secrets: $$"""{"{{slot}}":"{{Guid.CreateVersion7()}}"}"""));
        missing.Outcome.ShouldBe("secret_unavailable");
        missing.RevisionId.ShouldBe(rev1);

        var otherSlot = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, "other", otherSlot, Hash())).ShouldBe("staged");
        (await PublishAsync(auth, hashes, group, rev1, Guid.CreateVersion7(), Values(secrets: $$"""{"{{slot}}":"{{otherSlot}}"}""")))
            .Outcome.ShouldBe("secret_unavailable");

        const string otherGroup = "publish.other";
        (await BootstrapAsync(auth, hashes, otherGroup, Values())).ShouldBe("created");
        var foreign = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, otherGroup, slot, foreign, Hash())).ShouldBe("staged");
        (await PublishAsync(auth, hashes, group, rev1, Guid.CreateVersion7(), Values(secrets: $$"""{"{{slot}}":"{{foreign}}"}""")))
            .Outcome.ShouldBe("secret_unavailable");

        // Dropping a slot and a malformed hash are refused by CHECKs.
        var dropped = await Should.ThrowAsync<PostgresException>(
            () => PublishAsync(auth, hashes, group, rev1, Guid.CreateVersion7(), Values(secrets: "{}")));
        dropped.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        dropped.MessageText.ShouldContain("cannot drop a secret slot");
        var badHash = await PublishRawAsync(
            auth, hashes, group, rev1, Guid.CreateVersion7(), Values(secrets: $$"""{"{{slot}}":"{{v1}}"}"""), "sha256:xyz");
        badHash.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

        (await CountAsync(owner, "public.platform_setting_revision", "group_name = 'publish.unavailable'")).ShouldBe(2);
        (await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group)).ShouldBe(rev1);
    }

    [Fact]
    public async Task Publish_RotationSupersedesTheOldActiveVersion()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "publish.rotate";
        const string slot = "token";
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        (await BootstrapAsync(auth, hashes, group, Values())).ShouldBe("created");
        var baseline = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group);
        var v1 = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, slot, v1, Hash())).ShouldBe("staged");
        var rev1 = Guid.CreateVersion7();
        (await PublishAsync(auth, hashes, group, baseline, rev1, Values(secrets: $$"""{"{{slot}}":"{{v1}}"}""")))
            .Outcome.ShouldBe("published");
        (await ScalarAsync<string[]>(
                owner, "select changed_secrets from public.platform_setting_revision where id = @id", null, ("id", rev1)))
            .ShouldBe(new[] { slot });
        (await ScalarAsync<bool>(
                owner,
                "select previous_values = @values and predecessor_id = @baseline and seq = 2 from public.platform_setting_revision where id = @id",
                null,
                ("id", rev1),
                ("values", Values()),
                ("baseline", baseline)))
            .ShouldBeTrue();
        (await ScalarAsync<string>(
                auth,
                "select secret_rotated::text from evidgate.platform_setting_view(@hashes, @g)",
                null,
                ("hashes", hashes),
                ("g", group)))
            .ShouldContain(slot);
        (await CountAsync(owner, "public.platform_setting_notice", "group_name = 'publish.rotate'")).ShouldBe(1);

        var v2 = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, slot, v2, Hash())).ShouldBe("staged");
        var rev2 = Guid.CreateVersion7();
        (await PublishAsync(auth, hashes, group, rev1, rev2, Values(secrets: $$"""{"{{slot}}":"{{v2}}"}""")))
            .Outcome.ShouldBe("published");
        (await SecretStateAsync(owner, v1)).ShouldBe("superseded");
        (await SecretStateAsync(owner, v2)).ShouldBe("active");
        (await ScalarAsync<string?>(
                owner, "select superseded_at::text from public.platform_secret_version where id = @id", null, ("id", v1)))
            .ShouldNotBeNull();
        (await CountAsync(owner, "public.platform_setting_notice", "group_name = 'publish.rotate'")).ShouldBe(2);
        (await CountAsync(owner, "public.platform_operator_audit", "action = 'platform_setting.publish' and setting_group = 'publish.rotate'"))
            .ShouldBe(2);

        // An already superseded version cannot be published again.
        (await PublishAsync(auth, hashes, group, rev2, Guid.CreateVersion7(), Values(secrets: $$"""{"{{slot}}":"{{v1}}"}""")))
            .Outcome.ShouldBe("secret_unavailable");
    }

    [Fact]
    public async Task ConcurrentPublishes_FromOneExpectedRevision_OneWins_OneStale()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "concurrent.group";
        // The winner's transaction stays open while the test waits for the loser to block, which must not race
        // the function's own two-second lock timeout on a loaded host.
        await ExecuteAsync(
            owner,
            "alter function evidgate.platform_setting_publish(bytea[], text, uuid, uuid, integer, jsonb, text, text) "
            + "set lock_timeout = '30s'");
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        (await BootstrapAsync(auth, hashes, group, Values())).ShouldBe("created");
        var baseline = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group);

        var winnerId = Guid.CreateVersion7();
        var loserId = Guid.CreateVersion7();
        var winnerValues = Values("""{"max_lifetime_days":50}""");
        var loserValues = Values("""{"max_lifetime_days":51}""");
        await using var winner = await OpenAsync(Named(_fixture.OperatorAuthConnectionString(database), "settings-winner"));
        await using var loser = await OpenAsync(Named(_fixture.OperatorAuthConnectionString(database), "settings-loser"));

        await using var tx = await winner.BeginTransactionAsync(Token);
        var won = await PublishAsync(winner, hashes, group, baseline, winnerId, winnerValues, tx);
        won.Outcome.ShouldBe("published");

        var loserTask = Task.Run(
            () => PublishAsync(loser, hashes, group, baseline, loserId, loserValues),
            Token);
        var blocked = await WaitUntilAsync(
            async () => await ScalarAsync<long>(
                owner,
                """
                select count(*) from pg_stat_activity
                 where datname = current_database() and application_name = 'settings-loser'
                   and wait_event_type = 'Lock'
                """,
                null) == 1,
            TimeSpan.FromSeconds(5));
        blocked.ShouldBeTrue("the second publish waits on the pointer row the first holds");

        await tx.CommitAsync(Token);
        var lost = await loserTask;
        lost.Outcome.ShouldBe("stale");
        lost.RevisionId.ShouldBe(winnerId, "the loser is told the winner's revision, never its submitted data");

        (await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group)).ShouldBe(winnerId);
        (await ScalarAsync<bool>(
                owner, "select new_values = @values from public.platform_setting_revision where id = @id", null,
                ("id", winnerId), ("values", winnerValues)))
            .ShouldBeTrue();
        (await CountAsync(owner, "public.platform_setting_revision", $"id = '{loserId}'")).ShouldBe(0);
        (await CountAsync(owner, "public.platform_setting_revision", "group_name = 'concurrent.group'")).ShouldBe(2);
        (await CountAsync(owner, "public.platform_setting_notice", "group_name = 'concurrent.group'")).ShouldBe(1);
        (await CountAsync(
            owner,
            "public.platform_operator_audit",
            $"action = 'platform_setting.publish' and setting_revision_id = '{winnerId}'")).ShouldBe(1);
    }

    [Fact]
    public async Task FailedPublish_DuplicateRevisionAndDroppedSlot_ChangeNothing()
    {
        await using var scene = await OpenPublishedAsync();
        await SnapshotAsync(scene, "baseline");

        // Commit failure: the revision id already exists.
        (await PublishRawAsync(
                scene.Auth, scene.Hashes, scene.Group, scene.Rev, scene.Rev,
                Values("""{"max_lifetime_days":60}""", $$"""{"token":"{{scene.Version}}"}"""),
                "sha256:" + new string('b', 64)))
            .SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        await SnapshotAsync(scene, "duplicate revision id");

        // Validation failure: a publish cannot drop a secret slot.
        (await PublishRawAsync(
                scene.Auth, scene.Hashes, scene.Group, scene.Rev, Guid.CreateVersion7(),
                Values(secrets: "{}"), "sha256:" + new string('c', 64)))
            .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        await SnapshotAsync(scene, "dropped secret slot");
    }

    [Fact]
    public async Task FailedPublish_BadHashAndUnavailableSecret_ChangeNothing()
    {
        await using var scene = await OpenPublishedAsync();
        await SnapshotAsync(scene, "baseline");

        // A malformed hash is refused by the CHECK.
        (await PublishRawAsync(
                scene.Auth, scene.Hashes, scene.Group, scene.Rev, Guid.CreateVersion7(),
                Values(secrets: $$"""{"token":"{{scene.Version}}"}"""), "sha256:xyz"))
            .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        await SnapshotAsync(scene, "bad hash");

        // Secret check failure: the named version is not staged.
        (await PublishAsync(
                scene.Auth, scene.Hashes, scene.Group, scene.Rev, Guid.CreateVersion7(),
                Values(secrets: $$"""{"token":"{{Guid.CreateVersion7()}}"}""")))
            .Outcome.ShouldBe("secret_unavailable");
        await SnapshotAsync(scene, "secret unavailable");
    }

    private async Task<PublishedScene> OpenPublishedAsync()
    {
        var database = await _fixture.CreateDatabaseAsync();
        var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));
        const string group = "atomic.publish";
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        (await BootstrapAsync(auth, hashes, group, Values())).ShouldBe("created");
        var baseline = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group);
        var version = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, "token", version, Hash())).ShouldBe("staged");
        var revision = Guid.CreateVersion7();
        (await PublishAsync(auth, hashes, group, baseline, revision, Values(secrets: $$"""{"token":"{{version}}"}""")))
            .Outcome.ShouldBe("published");
        return new PublishedScene(owner, auth, hashes, group, revision, version);
    }

    private static async Task SnapshotAsync(PublishedScene scene, string label)
    {
        (await PlatformSettingsSchemaTests.CurrentRevisionAsync(scene.Owner, scene.Group))
            .ShouldBe(scene.Rev, $"{label}: pointer unchanged");
        (await CountAsync(scene.Owner, "public.platform_setting_revision", "group_name = 'atomic.publish'"))
            .ShouldBe(2, $"{label}: revision unchanged");
        (await CountAsync(scene.Owner, "public.platform_setting_notice", "group_name = 'atomic.publish'"))
            .ShouldBe(1, $"{label}: notice unchanged");
        (await CountAsync(scene.Owner, "public.platform_operator_audit", "setting_group = 'atomic.publish'"))
            .ShouldBe(2, $"{label}: audit unchanged");
        (await SecretStateAsync(scene.Owner, scene.Version)).ShouldBe("active", $"{label}: active secret unchanged");
    }

    private sealed record PublishedScene(
        NpgsqlConnection Owner,
        NpgsqlConnection Auth,
        byte[][] Hashes,
        string Group,
        Guid Rev,
        Guid Version) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Auth.DisposeAsync();
            await Owner.DisposeAsync();
        }
    }

    private static string Named(string connectionString, string name) =>
        new NpgsqlConnectionStringBuilder(connectionString) { ApplicationName = name }.ConnectionString;

    private static Task<string> SecretStateAsync(NpgsqlConnection owner, Guid id) =>
        ScalarAsync<string>(
            owner, "select state from public.platform_secret_version where id = @id", null, ("id", id));

    private static async Task<PostgresException> PublishRawAsync(
        NpgsqlConnection connection,
        byte[][] hashes,
        string group,
        Guid expected,
        Guid revision,
        string values,
        string hash)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "select * from evidgate.platform_setting_publish(@hashes, @group, @expected, @revision, 1, @values, @hash, 'req-raw')";
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        command.Parameters.AddWithValue("group", group);
        command.Parameters.AddWithValue("expected", expected);
        command.Parameters.AddWithValue("revision", revision);
        command.Parameters.Add(new NpgsqlParameter("values", NpgsqlDbType.Jsonb) { Value = values });
        command.Parameters.AddWithValue("hash", hash);
        return await Should.ThrowAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Token));
    }
}
