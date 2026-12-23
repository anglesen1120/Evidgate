using Npgsql;
using NpgsqlTypes;
using Shouldly;
using Xunit;
using static Persistence.IntegrationTests.PlatformSettingsTestSupport;

namespace Persistence.IntegrationTests;

/// <summary>
/// The definer outcomes of migration 0162 as the real runtime roles: bootstrap, view, history and
/// secret staging. Sessions gate every staff call, a changed secret slot needs a sign-in no older
/// than fifteen minutes, and a tenant transaction cannot write platform settings.
/// </summary>
[Collection(PersistenceSuite.Name)]
[Trait("Category", "Docker")]
public sealed partial class PlatformSettingsDefinerTests
{
    private readonly PostgresPersistenceFixture _fixture;

    public PlatformSettingsDefinerTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Bootstrap_RequiresLiveSession_AndUnknownGroupViewAnswersNoRows()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));
        await using var app = await OpenAsync(_fixture.AppConnectionString(database));

        var group = "bootstrap.group";
        var values = Values();
        (await BootstrapAsync(auth, [], group, values)).ShouldBe("unauthenticated");

        var operatorId = await AddOperatorAsync(owner);
        var expired = await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1), live: false);
        (await BootstrapAsync(auth, [expired], group, values)).ShouldBe("unauthenticated");
        (await CountAsync(owner, "public.platform_setting_revision")).ShouldBe(0, "no refused call writes");

        var hash = await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1));
        var hashes = new[] { hash };
        (await BootstrapAsync(auth, hashes, group, values)).ShouldBe("created");
        var baseline = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group);
        (await ScalarAsync<Guid>(
                app, "select revision_id from evidgate.platform_setting_effective(@g)", null, ("g", group)))
            .ShouldBe(baseline);
        (await ScalarAsync<long>(
                app, "select seq from evidgate.platform_setting_effective(@g)", null, ("g", group)))
            .ShouldBe(1);
        (await ScalarAsync<bool>(
                app, "select new_values = @values from evidgate.platform_setting_effective(@g)", null,
                ("g", group), ("values", values)))
            .ShouldBeTrue();
        (await ScalarAsync<long>(
                app, "select count(*) from evidgate.platform_setting_effective('missing.group')", null))
            .ShouldBe(0, "an unknown group has no effective row");
    }

    [Fact]
    public async Task Bootstrap_SecondCall_LeavesTheBaselineAlone()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "bootstrap.exists";
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        (await BootstrapAsync(auth, hashes, group, Values())).ShouldBe("created");
        var baseline = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group);

        (await BootstrapAsync(auth, hashes, group, Values("""{"max_lifetime_days":99}"""))).ShouldBe("exists");
        (await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group)).ShouldBe(baseline);
        (await CountAsync(owner, "public.platform_setting_revision")).ShouldBe(1);
        (await ScalarAsync<bool>(
                owner, "select new_values = @values from public.platform_setting_revision where id = @id", null,
                ("id", baseline), ("values", Values())))
            .ShouldBeTrue();
        (await CountAsync(owner, "public.platform_operator_audit", "action = 'platform_setting.bootstrap'"))
            .ShouldBe(1, "the existing baseline is not audited a second time");
    }

    [Fact]
    public async Task Bootstrap_ConcurrentFirstReads_CreateOneBaseline()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "race.group";
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        var connections = new List<NpgsqlConnection>();
        for (var i = 0; i < 8; i++)
        {
            connections.Add(await OpenAsync(_fixture.OperatorAuthConnectionString(database)));
        }

        var outcomes = await Task.WhenAll(connections.Select(async connection =>
        {
            await using (connection)
            {
                return await BootstrapAsync(connection, hashes, group, Values());
            }
        }));
        outcomes.Count(outcome => outcome == "created").ShouldBe(1);
        outcomes.Count(outcome => outcome == "exists").ShouldBe(7);
        (await CountAsync(owner, "public.platform_setting_revision", "group_name = 'race.group'")).ShouldBe(1);
        (await CountAsync(owner, "public.platform_setting_current", "group_name = 'race.group'")).ShouldBe(1);
        (await CountAsync(
            owner,
            "public.platform_operator_audit",
            "setting_group = 'race.group' and action = 'platform_setting.bootstrap'")).ShouldBe(1);
    }

    [Fact]
    public async Task ViewAndHistory_RequireLiveSession_AndViewAnswersTheCurrentRevision()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "history.group";
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        (await BootstrapAsync(auth, hashes, group, Values("""{"max_lifetime_days":1}"""))).ShouldBe("created");

        var unsigned = Array.Empty<byte[]>();
        (await ScalarAsync<long>(auth, "select count(*) from evidgate.platform_setting_view(@hashes, @g)", null,
                ("hashes", unsigned), ("g", group)))
            .ShouldBe(0, "view without a session answers no rows");
        (await ScalarAsync<long>(auth, "select count(*) from evidgate.platform_setting_view(@hashes, 'missing.group')", null,
                ("hashes", hashes)))
            .ShouldBe(0, "view of an unknown group answers no rows");
        (await ScalarAsync<long>(auth, "select count(*) from evidgate.platform_setting_history(@hashes, @g, null, 10)", null,
                ("hashes", unsigned), ("g", group)))
            .ShouldBe(0, "history without a session answers no rows");
        (await ScalarAsync<long>(auth, "select count(*) from evidgate.platform_setting_history(@hashes, 'missing.group', null, 10)", null,
                ("hashes", hashes)))
            .ShouldBe(0);

        var expired = await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1), live: false);
        (await ScalarAsync<long>(auth, "select count(*) from evidgate.platform_setting_view(@hashes, @g)", null,
                ("hashes", new[] { expired }), ("g", group)))
            .ShouldBe(0, "an expired session answers no rows");

        (await ScalarAsync<long>(auth, "select count(*) from evidgate.platform_setting_view(@hashes, @g)", null,
                ("hashes", hashes), ("g", group)))
            .ShouldBe(1);
        (await ScalarAsync<string>(
                auth,
                "select new_values -> 'fields' ->> 'max_lifetime_days' from evidgate.platform_setting_view(@hashes, @g)",
                null,
                ("hashes", hashes),
                ("g", group)))
            .ShouldBe("1");
    }

    [Fact]
    public async Task History_PagesNewestFirstWithoutGapsOrRepeats()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "paging.group";
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        (await BootstrapAsync(auth, hashes, group, Values("""{"max_lifetime_days":1}"""))).ShouldBe("created");
        var current = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group);
        for (var i = 2; i <= 5; i++)
        {
            var next = Guid.CreateVersion7();
            (await PublishAsync(auth, hashes, group, current, next, Values($$"""{"max_lifetime_days":{{i}}}"""))).Outcome
                .ShouldBe("published");
            current = next;
        }

        var seen = new List<long>();
        Guid? before = null;
        for (var page = 0; page < 3; page++)
        {
            var rows = await HistoryPageAsync(auth, hashes, group, before, 2);
            rows.Select(row => row.Seq).ShouldBe(page switch
            {
                0 => new long[] { 5, 4 },
                1 => new long[] { 3, 2 },
                _ => new long[] { 1 },
            });
            seen.AddRange(rows.Select(row => row.Seq));
            before = rows[^1].Id;
        }

        seen.ShouldBe(new List<long> { 5, 4, 3, 2, 1 }, "newest first, without gaps or repeats");
    }

    [Fact]
    public async Task History_BeforeIdFromAnotherGroup_IsNotFollowed()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        (await BootstrapAsync(auth, hashes, "cursor.own", Values())).ShouldBe("created");
        (await BootstrapAsync(auth, hashes, "cursor.other", Values())).ShouldBe("created");

        // The other group reaches sequence 3; the requested group reaches sequence 5.
        var own = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, "cursor.own");
        for (var i = 2; i <= 5; i++)
        {
            var next = Guid.CreateVersion7();
            (await PublishAsync(auth, hashes, "cursor.own", own, next, Values($$"""{"max_lifetime_days":{{i}}}"""))).Outcome
                .ShouldBe("published");
            own = next;
        }

        var other = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, "cursor.other");
        for (var i = 2; i <= 3; i++)
        {
            var next = Guid.CreateVersion7();
            (await PublishAsync(auth, hashes, "cursor.other", other, next, Values($$"""{"max_lifetime_days":{{i}}}"""))).Outcome
                .ShouldBe("published");
            other = next;
        }

        // A cursor naming the other group's revision is not a position in this group's history.
        (await ScalarAsync<long>(
                auth,
                "select count(*) from evidgate.platform_setting_history(@hashes, 'cursor.own', @before, 10)",
                null,
                ("hashes", hashes),
                ("before", other)))
            .ShouldBe(0);

        // Positive control: the same cursor with this group's own revision pages the older rows.
        var ownSeqs = await HistoryPageAsync(auth, hashes, "cursor.own", own, 10);
        ownSeqs.Select(row => row.Seq).ShouldBe(new long[] { 4, 3, 2, 1 });
    }

    [Fact]
    public async Task SecretStage_RequiresLiveSession_AndFreshSignIn()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "stage.group";
        var slot = "token";
        var operatorId = await AddOperatorAsync(owner);
        var versionId = Guid.CreateVersion7();

        (await StageAsync(auth, [], group, slot, versionId, Hash())).ShouldBe("unauthenticated");
        var expired = await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1), live: false);
        (await StageAsync(auth, [expired], group, slot, versionId, Hash())).ShouldBe("unauthenticated");
        var stale = await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(20));
        (await StageAsync(auth, [stale], group, slot, versionId, Hash())).ShouldBe("sign_in_required");
        (await CountAsync(owner, "public.platform_secret_version")).ShouldBe(0, "a refused stage stores nothing");
        (await CountAsync(owner, "public.platform_operator_audit", "setting_group is not null")).ShouldBe(0, "a refused stage audits nothing");

        var fresh = await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1));
        var ciphertext = Hash();
        (await StageAsync(auth, [fresh], group, slot, versionId, ciphertext)).ShouldBe("staged");
        (await ScalarAsync<string>(
                owner, "select state from public.platform_secret_version where id = @id", null, ("id", versionId)))
            .ShouldBe("staged");
        (await ScalarAsync<byte[]>(
                owner, "select ciphertext from public.platform_secret_version where id = @id", null, ("id", versionId)))
            .ShouldBe(ciphertext);
        (await ScalarAsync<string>(
                owner,
                """
                select action || ':' || setting_group || ':' || operator_id || ':' || coalesce(setting_revision_id::text, 'none')
                  from public.platform_operator_audit where action = 'platform_setting.secret.stage'
                """,
                null))
            .ShouldBe($"platform_setting.secret.stage:{group}:{operatorId}:none");
        (await ScalarAsync<string>(
                owner,
                "select row_to_json(a)::text from public.platform_operator_audit a where action = 'platform_setting.secret.stage'",
                null))
            .ShouldNotContain(Convert.ToHexStringLower(ciphertext));
    }

    [Fact]
    public async Task PlatformSettingsWrites_AreRefusedInsideTenantTransaction()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "tenant.group";
        var operatorId = await AddOperatorAsync(owner);
        var hash = await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1));
        var hashes = new[] { hash };
        (await BootstrapAsync(auth, hashes, group, Values())).ShouldBe("created");
        var baseline = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group);

        var error = await InsideTenantTransactionAsync(
            auth,
            tx => StageAsync(auth, hashes, group, "token", Guid.CreateVersion7(), Hash(), tx));
        error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

        error = await InsideTenantTransactionAsync(
            auth,
            tx => BootstrapAsync(auth, hashes, "tenant.new", Values(), tx));
        error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

        error = await InsideTenantTransactionAsync(
            auth,
            tx => PublishAsync(auth, hashes, group, baseline, Guid.CreateVersion7(), Values(), tx));
        error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

        (await CountAsync(owner, "public.platform_setting_revision")).ShouldBe(1);
        (await CountAsync(owner, "public.platform_secret_version")).ShouldBe(0);
        (await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group)).ShouldBe(baseline);
    }

    private static async Task<List<(Guid Id, long Seq)>> HistoryPageAsync(
        NpgsqlConnection connection, byte[][] hashes, string group, Guid? before, int limit)
    {
        var rows = new List<(Guid Id, long Seq)>();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "select revision_id, seq from evidgate.platform_setting_history(@hashes, @g, @before, @limit)";
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        command.Parameters.AddWithValue("g", group);
        command.Parameters.Add(new NpgsqlParameter("before", NpgsqlDbType.Uuid)
        {
            Value = before.HasValue ? before.Value : DBNull.Value,
        });
        command.Parameters.AddWithValue("limit", limit);
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
        {
            rows.Add((reader.GetGuid(0), reader.GetInt64(1)));
        }

        return rows;
    }

    private static async Task<PostgresException> InsideTenantTransactionAsync(
        NpgsqlConnection connection, Func<NpgsqlTransaction, Task> action)
    {
        await using var tx = await connection.BeginTransactionAsync(Token);
        await using (var set = connection.CreateCommand())
        {
            set.Transaction = tx;
            set.CommandText = "select set_config('evidgate.org_id', @org, true)";
            set.Parameters.AddWithValue("org", Guid.CreateVersion7().ToString());
            await set.ExecuteScalarAsync(Token);
        }

        PostgresException? captured = null;
        await Should.ThrowAsync<PostgresException>(async () =>
        {
            try
            {
                await action(tx);
            }
            catch (PostgresException exception)
            {
                captured = exception;
                throw;
            }
        });
        await tx.RollbackAsync(Token);
        return captured!;
    }
}
