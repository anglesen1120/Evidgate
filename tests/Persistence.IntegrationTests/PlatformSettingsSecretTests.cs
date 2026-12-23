using System.Security.Cryptography;
using Npgsql;
using Shouldly;
using Xunit;
using static Persistence.IntegrationTests.PlatformSettingsTestSupport;

namespace Persistence.IntegrationTests;

/// <summary>
/// The secret half of the platform-settings schema: a version only moves forward, ciphertext never
/// reaches a revision, audit or read path, and the retire sweep erases only versions nothing will use.
/// </summary>
[Collection(PersistenceSuite.Name)]
[Trait("Category", "Docker")]
public sealed class PlatformSettingsSecretTests
{
    private readonly PostgresPersistenceFixture _fixture;

    public PlatformSettingsSecretTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task SecretVersionGuard_AllowsForwardTransitions_AndErasedRetirement()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "secret.guard";
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };

        var v1 = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, "slot", v1, Hash())).ShouldBe("staged");
        (await ExecuteAsync(owner, "update public.platform_secret_version set state = 'active', activated_at = now() where id = @id", ("id", v1)))
            .ShouldBe(1);
        (await ExecuteAsync(owner, "update public.platform_secret_version set state = 'superseded', superseded_at = now() where id = @id", ("id", v1)))
            .ShouldBe(1);
        (await ExecuteAsync(owner, "update public.platform_secret_version set state = 'retired', ciphertext = null, retired_at = now() where id = @id", ("id", v1)))
            .ShouldBe(1);
        (await ScalarAsync<string?>(
                owner,
                "select state || ':' || (ciphertext is null)::text from public.platform_secret_version where id = @id",
                null,
                ("id", v1)))
            .ShouldBe("retired:true");

        // A staged version may be retired directly, with its ciphertext erased.
        var v2 = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, "slot", v2, Hash())).ShouldBe("staged");
        (await ExecuteAsync(owner, "update public.platform_secret_version set state = 'retired', ciphertext = null, retired_at = now() where id = @id", ("id", v2)))
            .ShouldBe(1);
        (await ScalarAsync<string?>(
                owner, "select ciphertext::text from public.platform_secret_version where id = @id", null, ("id", v2)))
            .ShouldBeNull();
    }

    [Fact]
    public async Task SecretVersionGuard_RefusesBackwardTransitions_AndIdentityChanges()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "secret.refuse";
        var operatorId = await AddOperatorAsync(owner);
        var otherOperator = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };

        var active = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, "slot", active, Hash())).ShouldBe("staged");
        await ExecuteAsync(owner, "update public.platform_secret_version set state = 'active', activated_at = now() where id = @id", ("id", active));
        var staged = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, "slot", staged, Hash())).ShouldBe("staged");
        var superseded = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, "other", superseded, Hash())).ShouldBe("staged");
        await ExecuteAsync(owner, "update public.platform_secret_version set state = 'active', activated_at = now() where id = @id", ("id", superseded));
        await ExecuteAsync(owner, "update public.platform_secret_version set state = 'superseded', superseded_at = now() where id = @id", ("id", superseded));

        foreach (var (sql, parameters) in RefusedStatements(staged, active, superseded, otherOperator))
        {
            (await ErrorAsync(owner, sql, parameters)).SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, sql);
        }

        await ExecuteAsync(owner, "update public.platform_secret_version set state = 'retired', ciphertext = null, retired_at = now() where id = @id", ("id", superseded));
        (await ErrorAsync(owner, "update public.platform_secret_version set state = 'active' where id = @id", ("id", superseded)))
            .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        (await ErrorAsync(owner, "update public.platform_secret_version set ciphertext = @cipher where id = @id", ("id", superseded), ("cipher", Hash())))
            .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

        // A closed state CHECK and a fresh stage as positive control.
        (await ErrorAsync(
                owner,
                """
                insert into public.platform_secret_version (id, group_name, slot, ciphertext, staged_by, state)
                values (@id, @g, 'slot', @cipher, @op, 'bogus')
                """,
                ("id", Guid.CreateVersion7()),
                ("g", group),
                ("cipher", Hash()),
                ("op", operatorId)))
            .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        var fresh = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, "slot", fresh, Hash())).ShouldBe("staged");
        (await ScalarAsync<string>(owner, "select state from public.platform_secret_version where id = @id", null, ("id", fresh)))
            .ShouldBe("staged");
    }

    [Fact]
    public async Task SecretMarker_IsAbsentFromEveryTable_AndFromEveryReadPath()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));
        await using var app = await OpenAsync(_fixture.AppConnectionString(database));
        await using var superuser = await _fixture.OpenSuperuserAsync(database);

        var group = "marker.group";
        var slot = "api_key";
        var marker = "EVIDGATE_SYNTHETIC_SECRET_MARKER_" + Guid.NewGuid().ToString("N");
        var ciphertext = RandomNumberGenerator.GetBytes(32);
        var cipherHex = Convert.ToHexStringLower(ciphertext);
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };

        (await BootstrapAsync(auth, hashes, group, Values())).ShouldBe("created");
        var baseline = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group);
        var versionId = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, slot, versionId, ciphertext)).ShouldBe("staged");
        var published = Guid.CreateVersion7();
        (await PublishAsync(auth, hashes, group, baseline, published, Values(secrets: $$"""{"{{slot}}":"{{versionId}}"}""")))
            .Outcome.ShouldBe("published");

        // The ciphertext is served only through the consumer read, and only as bytes.
        (await ScalarAsync<byte[]>(
                app, "select evidgate.platform_secret_read(@g, @slot, @id)", null,
                ("g", group), ("slot", slot), ("id", versionId)))
            .ShouldBe(ciphertext);
        (await ScalarAsync<byte[]>(
                app, "select evidgate.platform_secret_read(@g, @slot, @id)", null,
                ("g", group), ("slot", slot), ("id", Guid.CreateVersion7())))
            .ShouldBeNull();

        var view = await ScalarAsync<string>(
            owner, "select row_to_json(v)::text from evidgate.platform_setting_view(@hashes, @g) v", null,
            ("hashes", hashes), ("g", group));
        foreach (var text in new[] { view }.Concat(await SurfacesAsync(owner, app, hashes, group)))
        {
            text.ShouldNotContain(marker);
            text.ShouldNotContain(cipherHex);
        }

        view.ShouldContain(slot);
        view.ShouldContain(versionId.ToString());

        // A whole-schema scan as the superuser: no text/json column holds the marker and no bytea
        // column outside platform_secret_version.ciphertext holds the ciphertext bytes.
        (await ScanTextAsync(superuser, marker)).ShouldBe(0, "the plaintext marker must not be stored anywhere");
        (await ScanByteaAsync(superuser, cipherHex, "platform_secret_version")).ShouldBe(0);
    }

    [Fact]
    public async Task RetiredSecretCiphertext_IsErasedFromTheWholeSchema()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));
        await using var workerSched = await OpenAsync(_fixture.WorkerSchedConnectionString(database));
        await using var superuser = await _fixture.OpenSuperuserAsync(database);

        var group = "erase.group";
        var marker = "EVIDGATE_ERASED_MARKER_" + Guid.NewGuid().ToString("N");
        var stagedCipher = RandomNumberGenerator.GetBytes(32);
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };

        var stagedId = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, "other_slot", stagedId, stagedCipher)).ShouldBe("staged");
        await ExecuteAsync(
            owner,
            "update public.platform_secret_version set created_at = now() - interval '2 hours' where id = @id",
            ("id", stagedId));

        (await RetireAsync(workerSched, 100)).ShouldBe(1);
        (await ScalarAsync<string?>(
                owner, "select ciphertext::text from public.platform_secret_version where id = @id", null, ("id", stagedId)))
            .ShouldBeNull();
        (await ScanByteaAsync(superuser, Convert.ToHexStringLower(stagedCipher), allowedTable: null)).ShouldBe(0);
        (await ScanTextAsync(superuser, marker)).ShouldBe(0);
    }

    [Fact]
    public async Task RetireSweep_ErasesOnlyUnusedVersions_AndNeverTheActiveOne()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));
        await using var workerSched = await OpenAsync(_fixture.WorkerSchedConnectionString(database));

        var group = "retire.group";
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        var (active1, active2, dueStaged, freshStaged) =
            await SeedRetireVersionsAsync(owner, auth, hashes, group);

        (await RetireAsync(workerSched, 100)).ShouldBe(2);
        (await StateAsync(owner, active1)).ShouldBe("retired:true", "a superseded version past its grace is erased");
        (await StateAsync(owner, dueStaged)).ShouldBe("retired:true", "an untaken staged version past an hour is erased");
        (await StateAsync(owner, active2)).ShouldBe("active:false", "the active version is never retired");
        (await StateAsync(owner, freshStaged)).ShouldBe("staged:false", "a fresh staged version waits");

        var audit = await ScalarAsync<string>(
            owner,
            """
            select actor || ':' || action || ':' || removed || ':' || batch_limit || ':' || budget_exhausted
              from public.platform_sweep_audit where action = 'platform_secret.retire'
            """,
            null);
        audit.ShouldBe("evidgate_worker_sched:platform_secret.retire:2:100:false");

        (await RetireAsync(workerSched, 100)).ShouldBe(0);
        (await CountAsync(owner, "public.platform_sweep_audit", "action = 'platform_secret.retire'"))
            .ShouldBe(1, "a sweep that retired nothing writes no audit row");
    }

    private static (string Sql, (string Name, object? Value)[] Parameters)[] RefusedStatements(
        Guid staged, Guid active, Guid superseded, Guid otherOperator) =>
    [
        ("delete from public.platform_secret_version where id = @id", [("id", staged)]),
        ("update public.platform_secret_version set slot = 'other' where id = @id", [("id", staged)]),
        ("update public.platform_secret_version set group_name = 'other.group' where id = @id", [("id", staged)]),
        ("update public.platform_secret_version set id = @new where id = @id", [("id", staged), ("new", Guid.CreateVersion7())]),
        ("update public.platform_secret_version set staged_by = @other where id = @id",
            [("id", staged), ("other", otherOperator)]),
        ("update public.platform_secret_version set ciphertext = @cipher where id = @id", [("id", staged), ("cipher", Hash())]),
        ("update public.platform_secret_version set state = 'superseded' where id = @id", [("id", staged)]),
        ("update public.platform_secret_version set state = 'staged' where id = @id", [("id", active)]),
        ("update public.platform_secret_version set state = 'active' where id = @id", [("id", superseded)]),
    ];

    private static async Task<string[]> SurfacesAsync(
        NpgsqlConnection owner, NpgsqlConnection app, byte[][] hashes, string group)
    {
        var history = await ScalarAsync<string>(
            owner,
            "select string_agg(row_to_json(h)::text, '|') from evidgate.platform_setting_history(@hashes, @g, null, 10) h",
            null,
            ("hashes", hashes),
            ("g", group));
        var effective = await ScalarAsync<string>(
            app, "select row_to_json(e)::text from evidgate.platform_setting_effective(@g) e", null, ("g", group));
        var stored = await ScalarAsync<string>(
            owner,
            """
            select coalesce(string_agg(r.new_values::text, '|'), '')
                   || coalesce((select string_agg(row_to_json(a)::text, '|') from public.platform_operator_audit a
                                 where setting_group = @g), '')
                   || coalesce((select string_agg(row_to_json(n)::text, '|') from public.platform_setting_notice n
                                 where group_name = @g), '')
              from public.platform_setting_revision r where r.group_name = @g
            """,
            null,
            ("g", group));
        return [history, effective, stored];
    }

    private static async Task<(Guid Active1, Guid Active2, Guid DueStaged, Guid FreshStaged)> SeedRetireVersionsAsync(
        NpgsqlConnection owner, NpgsqlConnection auth, byte[][] hashes, string group)
    {
        (await BootstrapAsync(auth, hashes, group, Values())).ShouldBe("created");
        var baseline = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group);
        var active1 = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, "slot", active1, Hash())).ShouldBe("staged");
        var rev1 = Guid.CreateVersion7();
        (await PublishAsync(auth, hashes, group, baseline, rev1, Values(secrets: $$"""{"slot":"{{active1}}"}""")))
            .Outcome.ShouldBe("published");
        var active2 = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, "slot", active2, Hash())).ShouldBe("staged");
        var rev2 = Guid.CreateVersion7();
        (await PublishAsync(auth, hashes, group, rev1, rev2, Values(secrets: $$"""{"slot":"{{active2}}"}""")))
            .Outcome.ShouldBe("published");
        var dueStaged = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, "spare", dueStaged, Hash())).ShouldBe("staged");
        var freshStaged = Guid.CreateVersion7();
        (await StageAsync(auth, hashes, group, "spare", freshStaged, Hash())).ShouldBe("staged");
        await AgeAsync(owner, active1, active2, dueStaged);
        return (active1, active2, dueStaged, freshStaged);
    }

    private static async Task AgeAsync(
        NpgsqlConnection owner, Guid superseded, Guid active, Guid dueStaged)
    {
        await ExecuteAsync(
            owner,
            """
            update public.platform_secret_version
               set created_at = now() - interval '2 hours',
                   superseded_at = case when id = @superseded then now() - interval '2 hours' else superseded_at end
             where id in (@superseded, @active, @dueStaged)
            """,
            ("superseded", superseded),
            ("active", active),
            ("dueStaged", dueStaged));
    }

    private static async Task<string?> StateAsync(NpgsqlConnection owner, Guid id) =>
        await ScalarAsync<string?>(
            owner,
            "select state || ':' || (ciphertext is null)::text from public.platform_secret_version where id = @id",
            null,
            ("id", id));
}
