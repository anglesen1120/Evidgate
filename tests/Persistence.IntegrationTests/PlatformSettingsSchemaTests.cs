using Npgsql;
using Shouldly;
using Xunit;
using static Persistence.IntegrationTests.PlatformSettingsTestSupport;

namespace Persistence.IntegrationTests;

/// <summary>
/// The database guard of the platform-settings tables: no runtime role holds a table privilege, the
/// revision and notice tables are append-only, and the current pointer cannot name another group's
/// revision.
/// </summary>
[Collection(PersistenceSuite.Name)]
[Trait("Category", "Docker")]
public sealed class PlatformSettingsSchemaTests
{
    private readonly PostgresPersistenceFixture _fixture;

    public PlatformSettingsSchemaTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    internal static readonly string[] Tables =
    [
        "platform_setting_revision",
        "platform_setting_current",
        "platform_setting_notice",
        "platform_secret_version",
    ];

    private static readonly string[] RuntimeRoles =
    [
        "evidgate_app", "evidgate_operator", "evidgate_worker", "evidgate_worker_sched",
        "evidgate_platform_operator", "evidgate_operator_auth",
    ];

    [Fact]
    public async Task RuntimeRoles_HoldNoTablePrivilege_AndHoldOnlyTheirOwnDefiner()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));

        foreach (var role in RuntimeRoles)
        {
            foreach (var table in Tables)
            {
                foreach (var privilege in new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE" })
                {
                    (await ScalarAsync<bool>(
                            owner,
                            $"select has_table_privilege('{role}', 'public.{table}', '{privilege}')",
                            null))
                        .ShouldBeFalse($"{role} must hold no {privilege} on {table}");
                }
            }
        }

        // Positive control: each role holds EXECUTE on its own definer and not on the other roles'.
        (await HasExecuteAsync(owner, "evidgate_operator_auth",
                "evidgate.platform_setting_bootstrap(bytea[], text, integer, jsonb, text, text)"))
            .ShouldBeTrue();
        (await HasExecuteAsync(owner, "evidgate_app", "evidgate.platform_setting_effective(text)")).ShouldBeTrue();
        (await HasExecuteAsync(owner, "evidgate_worker_sched", "evidgate.platform_secret_retire_unused(integer)"))
            .ShouldBeTrue();
        (await HasExecuteAsync(owner, "evidgate_app",
                "evidgate.platform_setting_bootstrap(bytea[], text, integer, jsonb, text, text)"))
            .ShouldBeFalse();
        (await HasExecuteAsync(owner, "evidgate_operator_auth", "evidgate.platform_setting_effective(text)"))
            .ShouldBeFalse();
        (await HasExecuteAsync(owner, "evidgate_worker_sched",
                "evidgate.platform_setting_publish(bytea[], text, uuid, uuid, integer, jsonb, text, text)"))
            .ShouldBeFalse();
    }

    [Fact]
    public async Task DirectTableAccess_IsRefusedByEveryRuntimeRole_WhileTheirDefinerRuns()
    {
        var database = await _fixture.CreateDatabaseAsync();
        var roleConnections = new[]
        {
            ("evidgate_app", _fixture.AppConnectionString(database)),
            ("evidgate_operator_auth", _fixture.OperatorAuthConnectionString(database)),
            ("evidgate_worker_sched", _fixture.WorkerSchedConnectionString(database)),
        };

        foreach (var (role, connectionString) in roleConnections)
        {
            await using var connection = await OpenAsync(connectionString);
            foreach (var table in Tables)
            {
                (await ErrorAsync(connection, $"select count(*) from public.{table}"))
                    .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, $"{role} SELECT {table}");
                var setColumn = table switch
                {
                    "platform_secret_version" => "state = state",
                    "platform_setting_current" => "version = version",
                    _ => "created_at = created_at",
                };
                (await ErrorAsync(connection, $"update public.{table} set {setColumn}"))
                    .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, $"{role} UPDATE {table}");
                (await ErrorAsync(connection, $"delete from public.{table}"))
                    .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, $"{role} DELETE {table}");
            }

            var newId = Guid.CreateVersion7();
            var hash = "sha256:" + new string('a', 64);
            var inserts = new (string Statement, (string Name, object? Value)[] Parameters)[]
            {
                ("""
                 insert into public.platform_setting_revision
                     (id, group_name, seq, schema_version, new_values, new_hash, actor_type)
                 values (@id, 'probe.group', 1, 1, '{}'::jsonb, @hash, 'system')
                 """, [("id", newId), ("hash", hash)]),
                ("insert into public.platform_setting_current (group_name, revision_id) values ('probe.group', @id)",
                    [("id", newId)]),
                ("insert into public.platform_setting_notice (group_name, revision_id) values ('probe.group', @id)",
                    [("id", newId)]),
                ("""
                 insert into public.platform_secret_version
                     (id, group_name, slot, ciphertext, staged_by)
                 values (@id, 'probe.group', 'slot', @cipher, @id)
                 """, [("id", newId), ("cipher", Hash())]),
            };
            foreach (var (statement, parameters) in inserts)
            {
                (await ErrorAsync(connection, statement, parameters))
                    .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, $"{role} {statement}");
            }

        }
    }

    [Fact]
    public async Task RuntimeRoles_OwnDefiner_RunsOnTheirConnection()
    {
        var database = await _fixture.CreateDatabaseAsync();
        var roleStatements = new[]
        {
            ("evidgate_app", "select count(*) from evidgate.platform_setting_effective('probe.group')"),
            ("evidgate_operator_auth", "select evidgate.platform_setting_bootstrap("
                + "array[]::bytea[], 'probe.group', 1, '{}'::jsonb, 'sha256:' || repeat('a', 64), null)"),
            ("evidgate_worker_sched", "select evidgate.platform_secret_retire_unused(10)"),
        };
        foreach (var (role, sql) in roleStatements)
        {
            await using var connection = await OpenAsync(role switch
            {
                "evidgate_app" => _fixture.AppConnectionString(database),
                "evidgate_operator_auth" => _fixture.OperatorAuthConnectionString(database),
                _ => _fixture.WorkerSchedConnectionString(database),
            });
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteScalarAsync(Token);
        }
    }

    [Fact]
    public async Task RevisionAndNotice_AreAppendOnly()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));
        await using var superuser = await _fixture.OpenSuperuserAsync(database);

        var group = "appendonly.group";
        var operatorId = await AddOperatorAsync(owner);
        var hash = await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1));
        (await BootstrapAsync(auth, [hash], group, Values())).ShouldBe("created");
        var baseline = await ScalarAsync<Guid>(
            owner, "select revision_id from public.platform_setting_current where group_name = @g", null, ("g", group));
        (await PublishAsync(auth, [hash], group, baseline, Guid.CreateVersion7(), Values("""{"max_lifetime_days":45}""")))
            .Outcome.ShouldBe("published");
        (await CountAsync(owner, "public.platform_setting_revision")).ShouldBe(2);
        (await CountAsync(owner, "public.platform_setting_notice")).ShouldBe(1);

        var statements = new[]
        {
            ("platform_setting_revision", "update public.platform_setting_revision set new_hash = new_hash"),
            ("platform_setting_revision", "delete from public.platform_setting_revision"),
            ("platform_setting_notice", "update public.platform_setting_notice set group_name = group_name"),
            ("platform_setting_notice", "delete from public.platform_setting_notice"),
        };
        foreach (var connection in new[] { owner, superuser })
        {
            foreach (var (table, statement) in statements)
            {
                var error = await ErrorAsync(connection, statement);
                error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, statement);
                error.MessageText.ShouldContain($"{table} is append-only");
            }
        }

        (await CountAsync(owner, "public.platform_setting_revision")).ShouldBe(2, "refused writes changed nothing");
        (await CountAsync(owner, "public.platform_setting_notice")).ShouldBe(1, "refused writes changed nothing");
    }

    [Fact]
    public async Task CurrentPointer_CannotNameAnotherGroupsRevision()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));
        await using var app = await OpenAsync(_fixture.AppConnectionString(database));

        var groupA = "alpha.group";
        var groupB = "beta.group";
        var operatorId = await AddOperatorAsync(owner);
        var hash = await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1));
        (await BootstrapAsync(auth, [hash], groupA, Values("""{"max_lifetime_days":11}"""))).ShouldBe("created");
        (await BootstrapAsync(auth, [hash], groupB, Values("""{"max_lifetime_days":22}"""))).ShouldBe("created");
        var revA = await CurrentRevisionAsync(owner, groupA);
        var revB = await CurrentRevisionAsync(owner, groupB);
        revA.ShouldNotBe(revB);

        // A pointer insert, an update and a notice can never pair one group with another group's revision.
        (await ErrorAsync(
                owner,
                "update public.platform_setting_current set revision_id = @rev where group_name = @g",
                ("rev", revB),
                ("g", groupA)))
            .SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        (await ErrorAsync(
                owner,
                "insert into public.platform_setting_current (group_name, revision_id) values ('gamma.group', @rev)",
                ("rev", revB)))
            .SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        (await ErrorAsync(
                owner,
                "insert into public.platform_setting_notice (group_name, revision_id) values (@g, @rev)",
                ("g", groupA),
                ("rev", revB)))
            .SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);

        // Positive control: the same update, naming a revision of its own group, is accepted.
        (await ExecuteAsync(
                owner,
                "update public.platform_setting_current set revision_id = @rev where group_name = @g",
                ("rev", revA),
                ("g", groupA)))
            .ShouldBe(1);
    }

    [Fact]
    public async Task GroupReads_AnswerOnlyTheirOwnRevision()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));
        await using var app = await OpenAsync(_fixture.AppConnectionString(database));

        var groupA = "alpha.group";
        var groupB = "beta.group";
        var operatorId = await AddOperatorAsync(owner);
        var hash = await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1));
        (await BootstrapAsync(auth, [hash], groupA, Values("""{"max_lifetime_days":11}"""))).ShouldBe("created");
        (await BootstrapAsync(auth, [hash], groupB, Values("""{"max_lifetime_days":22}"""))).ShouldBe("created");
        var revA = await CurrentRevisionAsync(owner, groupA);

        (await ScalarAsync<Guid>(
                app, "select revision_id from evidgate.platform_setting_effective(@g)", null, ("g", groupA)))
            .ShouldBe(revA);
        async Task<string> DaysAsync(string group) =>
            await ScalarAsync<string>(
                app,
                "select new_values -> 'fields' ->> 'max_lifetime_days' from evidgate.platform_setting_effective(@g)",
                null,
                ("g", group));
        (await DaysAsync(groupA)).ShouldBe("11");
        (await DaysAsync(groupB)).ShouldBe("22");
        (await ScalarAsync<long>(
                owner,
                "select count(*) from evidgate.platform_setting_history(@hashes, @g, null, 10)",
                null,
                ("hashes", new[] { hash }),
                ("g", groupA)))
            .ShouldBe(1);
    }

    internal static async Task<Guid> CurrentRevisionAsync(NpgsqlConnection owner, string group) =>
        await ScalarAsync<Guid>(
            owner, "select revision_id from public.platform_setting_current where group_name = @g", null, ("g", group));

    private static Task<bool> HasExecuteAsync(NpgsqlConnection connection, string role, string signature) =>
        ScalarAsync<bool>(
            connection,
            $"select has_function_privilege('{role}', '{signature}', 'EXECUTE')",
            null);
}
